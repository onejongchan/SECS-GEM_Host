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

/// <summary>HSMS-SS Active side (host): connects, selects, keeps the link alive and reconnects after T5.</summary>
public sealed class HsmsHost
{
    static readonly TimeSpan T3 = TimeSpan.FromSeconds(45);   // reply timeout
    static readonly TimeSpan T5 = TimeSpan.FromSeconds(10);   // connect separation
    static readonly TimeSpan T6 = TimeSpan.FromSeconds(5);    // control transaction timeout
    static readonly TimeSpan LinktestInterval = TimeSpan.FromSeconds(60);
    const int MaxMessageLength = 16 * 1024 * 1024;
    const ushort ControlSession = 0xFFFF;

    // HSMS SType values
    const byte SelectReq = 1, SelectRsp = 2, DeselectReq = 3, DeselectRsp = 4,
               LinktestReq = 5, LinktestRsp = 6, RejectReq = 7, SeparateReq = 9;

    sealed record Frame(byte SType, byte Status, SecsMessage? Message);

    readonly ConcurrentDictionary<uint, TaskCompletionSource<Frame>> _pending = new();
    readonly SemaphoreSlim _writeLock = new(1, 1);
    CancellationTokenSource? _cts;
    Task? _runTask;
    NetworkStream? _stream;
    ushort _deviceId;
    int _systemBytes;

    public event Action<string>? Log;
    public event Action<string>? StateChanged;

    /// <summary>Called on the receive thread for every primary message. The returned reply is sent only if the primary had W set.</summary>
    public Func<SecsMessage, SecsMessage?>? PrimaryHandler { get; set; }

    public bool IsSelected { get; private set; }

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
                IsSelected = true;
                SetState("Selected");

                // whichever ends first (socket closed, separate, linktest timeout) drops the connection
                await await Task.WhenAny(receive, LinktestLoopAsync(connCts.Token));
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) Log?.Invoke($"Connection error: {ex.Message}");
            }
            finally
            {
                connCts.Cancel();
                IsSelected = false;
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
            // shortcut: no T8 inter-character timeout; a stalled partial message is caught by the linktest T6 instead.
            await stream.ReadExactlyAsync(lenBuf, ct);
            int len = BinaryPrimitives.ReadInt32BigEndian(lenBuf);
            if (len < 10 || len > MaxMessageLength) throw new IOException($"Bad HSMS message length {len}");
            var buf = new byte[len];
            await stream.ReadExactlyAsync(buf, ct);

            byte h2 = buf[2], h3 = buf[3], stype = buf[5];
            uint sys = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(6));
            switch (stype)
            {
                case 0:
                    await OnDataAsync(buf, h2, h3, sys, ct);
                    break;
                case SelectReq:
                    await WriteAsync(ControlSession, 0, 0, SelectRsp, sys, null, ct);
                    break;
                case LinktestReq:
                    await WriteAsync(ControlSession, 0, 0, LinktestRsp, sys, null, ct);
                    break;
                case DeselectReq:
                    await WriteAsync(ControlSession, 0, 0, DeselectRsp, sys, null, ct);
                    Log?.Invoke("Deselect.req received");
                    return;
                case SeparateReq:
                    Log?.Invoke("Separate.req received");
                    return;
                case SelectRsp or DeselectRsp or LinktestRsp:
                    Complete(sys, new Frame(stype, h3, null));
                    break;
                case RejectReq:
                    Log?.Invoke($"Reject.req received (reason {h3})");
                    break;
                default:
                    Log?.Invoke($"Unknown SType {stype}");
                    break;
            }
        }
    }

    async Task OnDataAsync(byte[] buf, byte h2, byte h3, uint sys, CancellationToken ct)
    {
        SecsMessage msg;
        try
        {
            var body = buf.Length > 10 ? SecsItem.Decode(buf[10..]) : null;
            msg = new SecsMessage((byte)(h2 & 0x7F), h3, (h2 & 0x80) != 0, body) { SystemBytes = sys };
        }
        catch (Exception ex)
        {
            Log?.Invoke($"RECV S{h2 & 0x7F}F{h3} [sys={sys}] undecodable: {ex.Message}");
            if (h3 % 2 == 0 && _pending.TryRemove(sys, out var tcs)) tcs.TrySetException(ex);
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
