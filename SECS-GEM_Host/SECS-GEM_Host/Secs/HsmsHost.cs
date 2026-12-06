using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;

namespace SECS_GEM_Host.Secs;

public sealed record SecsMessage(byte S, byte F, bool W, SecsItem? Body)
{
    public uint SystemBytes { get; init; }

    public override string ToString() =>
        $"S{S}F{F}{(W ? " W" : "")} [sys={SystemBytes}]" + (Body == null ? "" : Environment.NewLine + Body.ToSml());
}

/// <summary>HSMS-SS Active side (host, SEMI E37.1): connects, selects, keeps the link alive and reconnects after T5.</summary>
public sealed class HsmsHost
{
    static readonly TimeSpan T3 = TimeSpan.FromSeconds(45);   // reply timeout
    static readonly TimeSpan T5 = TimeSpan.FromSeconds(10);   // connect separation
    static readonly TimeSpan T6 = TimeSpan.FromSeconds(5);    // control transaction timeout
    static readonly TimeSpan T8 = TimeSpan.FromSeconds(5);    // network intercharacter timeout
    static readonly TimeSpan LinktestInterval = TimeSpan.FromSeconds(60);
    const int MaxMessageLength = 16 * 1024 * 1024;
    const ushort ControlSession = 0xFFFF;

    // HSMS SType values
    const byte SelectReq = 1, SelectRsp = 2, DeselectRsp = 4, LinktestReq = 5, LinktestRsp = 6, RejectReq = 7, SeparateReq = 9;
    // Reject.req reason codes
    const byte STypeNotSupported = 1, PTypeNotSupported = 2, TransactionNotOpen = 3, EntityNotSelected = 4;

    sealed record Frame(byte SType, byte Status, SecsMessage? Message);

    readonly ConcurrentDictionary<uint, TaskCompletionSource<Frame>> _pending = new();
    readonly SemaphoreSlim _writeLock = new(1, 1);
    CancellationTokenSource? _cts;
    Task? _runTask;
    NetworkStream? _stream;
    ushort _deviceId;
    int _systemBytes;
    volatile bool _selected;

    public event Action<string>? Log;
    public event Action<string>? StateChanged;

    /// <summary>Called on the receive thread for every primary message. The returned reply is sent only if the primary had W set.</summary>
    public Func<SecsMessage, SecsMessage?>? PrimaryHandler { get; set; }

    public bool IsSelected => _selected;

    public void Start(string ip, int port, ushort deviceId)
    {
        if (_runTask != null) return;
        _deviceId = deviceId;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _runTask = Task.Run(() => RunAsync(ip, port, ct));
    }

    public async Task StopAsync()
    {
        if (_cts == null) return;
        if (IsSelected)
        {
            try { await WriteAsync(ControlSession, 0, 0, SeparateReq, NextSystemBytes(), null, CancellationToken.None); }
            catch { /* already gone */ }
        }
        _cts.Cancel();
        try { await _runTask!; } catch { }
        _cts = null;
        _runTask = null;
    }

    public async Task<SecsMessage?> SendAsync(SecsMessage msg)
    {
        if (!IsSelected) throw new InvalidOperationException("Not selected");
        if (msg.S > 127) throw new ArgumentException("Stream must be 0..127");
        uint sys = NextSystemBytes();
        var m = msg with { SystemBytes = sys };
        Log?.Invoke($"SEND {m}");
        Task Send() => WriteAsync(_deviceId, (byte)(m.S | (m.W ? 0x80 : 0)), m.F, 0, sys, m.Body?.Encode(), CancellationToken.None);
        if (!m.W) { await Send(); return null; }
        return (await TransactAsync(sys, Send, T3, CancellationToken.None)).Message;
    }

    async Task RunAsync(string ip, int port, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                SetState("Connecting");
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(ip, port, ct);
                _stream = tcp.GetStream();
                SetState("Connected");

                var receive = ReceiveLoopAsync(_stream, connCts.Token);
                uint sys = NextSystemBytes();
                var rsp = await TransactAsync(sys, () => WriteAsync(ControlSession, 0, 0, SelectReq, sys, null, connCts.Token), T6, connCts.Token);
                if (rsp.Status != 0) throw new IOException($"Select rejected (status {rsp.Status})");
                SetState("Selected");

                // whichever ends first (socket closed, separate, linktest or T8 timeout) drops the connection
                await await Task.WhenAny(receive, LinktestLoopAsync(connCts.Token));
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) Log?.Invoke($"Connection error: {ex.Message}");
            }
            finally
            {
                connCts.Cancel();
                _selected = false;
                _stream = null;
                foreach (var key in _pending.Keys)
                    if (_pending.TryRemove(key, out var tcs)) tcs.TrySetException(new IOException("Disconnected"));
                SetState("Disconnected");
            }

            try { await Task.Delay(T5, ct); } catch (OperationCanceledException) { }
        }
    }

    async Task ReceiveLoopAsync(NetworkStream stream, CancellationToken ct)
    {
        var lenBuf = new byte[4];
        while (true)
        {
            await stream.ReadExactlyAsync(lenBuf.AsMemory(0, 1), ct); // idle between messages: no timeout
            await ReadT8Async(stream, lenBuf.AsMemory(1), ct);
            int len = BinaryPrimitives.ReadInt32BigEndian(lenBuf);
            if (len < 10 || len > MaxMessageLength) throw new IOException($"Bad HSMS message length {len}");
            var buf = new byte[len];
            await ReadT8Async(stream, buf, ct);

            ushort session = BinaryPrimitives.ReadUInt16BigEndian(buf);
            byte h2 = buf[2], h3 = buf[3], ptype = buf[4], stype = buf[5];
            uint sys = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(6));
            if (ptype != 0)
            {
                await RejectAsync(session, ptype, PTypeNotSupported, sys, ct);
                continue;
            }
            switch (stype)
            {
                case 0:
                    await OnDataAsync(buf, session, h2, h3, sys, ct);
                    break;
                case LinktestReq:
                    await WriteAsync(ControlSession, 0, 0, LinktestRsp, sys, null, ct);
                    break;
                case SeparateReq:
                    Log?.Invoke("Separate.req received");
                    return;
                case SelectRsp or DeselectRsp or LinktestRsp:
                    if (!_pending.TryRemove(sys, out var tcs))
                    {
                        await RejectAsync(session, stype, TransactionNotOpen, sys, ct);
                        break;
                    }
                    // selected before the next read, so the equipment's first data message is not rejected
                    if (stype == SelectRsp && h3 == 0) _selected = true;
                    tcs.TrySetResult(new Frame(stype, h3, null));
                    break;
                case RejectReq:
                    Log?.Invoke($"Reject.req received (reason {h3}) [sys={sys}]");
                    if (_pending.TryRemove(sys, out var rejected)) rejected.TrySetException(new IOException($"Rejected by equipment (reason {h3})"));
                    break;
                default: // incl. Select.req and Deselect.req, which an HSMS-SS active entity does not accept
                    await RejectAsync(session, stype, STypeNotSupported, sys, ct);
                    break;
            }
        }
    }

    async Task OnDataAsync(byte[] buf, ushort session, byte h2, byte h3, uint sys, CancellationToken ct)
    {
        if (!_selected)
        {
            await RejectAsync(session, 0, EntityNotSelected, sys, ct);
            return;
        }
        byte s = (byte)(h2 & 0x7F);
        bool w = (h2 & 0x80) != 0;
        if (session != _deviceId)
        {
            Log?.Invoke($"RECV S{s}F{h3} [sys={sys}] ignored: Device ID {session}, expected {_deviceId}");
            return;
        }

        SecsMessage msg;
        try
        {
            msg = new SecsMessage(s, h3, w, buf.Length > 10 ? SecsItem.Decode(buf[10..]) : null) { SystemBytes = sys };
        }
        catch (Exception ex)
        {
            Log?.Invoke($"RECV S{s}F{h3} [sys={sys}] undecodable: {ex.Message}");
            if (h3 % 2 == 0)
            {
                if (_pending.TryRemove(sys, out var tcs)) tcs.TrySetException(ex);
            }
            else if (w)
            {
                Log?.Invoke($"SEND S{s}F0 [sys={sys}]");
                await WriteAsync(_deviceId, s, 0, 0, sys, null, ct); // abort instead of leaving the equipment to time out
            }
            return;
        }

        Log?.Invoke($"RECV {msg}");
        if (msg.F % 2 == 0) // even function (incl. F0 abort) is a reply
        {
            Complete(sys, new Frame(0, 0, msg));
            return;
        }

        var reply = PrimaryHandler?.Invoke(msg);
        if (reply == null || !msg.W) return;
        reply = reply with { SystemBytes = sys };
        Log?.Invoke($"SEND {reply}");
        await WriteAsync(_deviceId, reply.S, reply.F, 0, sys, reply.Body?.Encode(), ct);
    }

    Task RejectAsync(ushort session, byte rejectedType, byte reason, uint sys, CancellationToken ct)
    {
        Log?.Invoke($"Reject.req sent (reason {reason}, type {rejectedType}) [sys={sys}]");
        return WriteAsync(session, rejectedType, reason, RejectReq, sys, null, ct);
    }

    // T8: once a message has started, each further chunk must arrive within T8
    static async Task ReadT8Async(NetworkStream stream, Memory<byte> buffer, CancellationToken ct)
    {
        while (buffer.Length > 0)
        {
            int n;
            try { n = await stream.ReadAsync(buffer, ct).AsTask().WaitAsync(T8, ct); }
            catch (TimeoutException) { throw new IOException("T8 timeout (network intercharacter)"); }
            if (n == 0) throw new EndOfStreamException();
            buffer = buffer[n..];
        }
    }

    async Task LinktestLoopAsync(CancellationToken ct)
    {
        while (true)
        {
            await Task.Delay(LinktestInterval, ct);
            uint sys = NextSystemBytes();
            await TransactAsync(sys, () => WriteAsync(ControlSession, 0, 0, LinktestReq, sys, null, ct), T6, ct);
        }
    }

    async Task<Frame> TransactAsync(uint sys, Func<Task> send, TimeSpan timeout, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[sys] = tcs;
        try
        {
            await send();
            return await tcs.Task.WaitAsync(timeout, ct);
        }
        finally { _pending.TryRemove(sys, out _); }
    }

    void Complete(uint sys, Frame frame)
    {
        if (_pending.TryRemove(sys, out var tcs)) tcs.TrySetResult(frame);
        else Log?.Invoke($"Unexpected reply [sys={sys}] (late or unknown)");
    }

    async Task WriteAsync(ushort session, byte h2, byte h3, byte stype, uint sys, byte[]? body, CancellationToken ct)
    {
        var stream = _stream ?? throw new IOException("Not connected");
        body ??= Array.Empty<byte>();
        var buf = new byte[14 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(buf, 10 + body.Length);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(4), session);
        buf[6] = h2;
        buf[7] = h3;
        buf[9] = stype;
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(10), sys);
        body.CopyTo(buf, 14);

        await _writeLock.WaitAsync(ct);
        try { await stream.WriteAsync(buf, ct); }
        finally { _writeLock.Release(); }
    }

    uint NextSystemBytes() => (uint)Interlocked.Increment(ref _systemBytes);

    void SetState(string state) => StateChanged?.Invoke(state);
}
