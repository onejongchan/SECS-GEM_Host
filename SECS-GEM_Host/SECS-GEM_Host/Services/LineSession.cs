using System.Net.Sockets;
using System.Windows.Threading;
using SecsGem;
using SecsGem.Simulation.Lots;

namespace SECS_GEM_Host.Services;

/// <summary>
/// 장비 구성의 장비들과의 연결(LineHost). 기본 연결(SecsSession)과 따로 돌아서 둘을 함께 써도 된다.
/// UI 스레드에서만 쓰고, 이벤트도 UI 스레드로 온다.
/// </summary>
public sealed class LineSession
{
    readonly SecsSession _basic;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    public LineSession(SecsSession basic)
    {
        _basic = basic;
        _timer.Tick += (_, _) => Changed?.Invoke();
    }

    /// <summary>연결을 시작하지 않았으면 null.</summary>
    public LineHost? Host { get; private set; }

    /// <summary>연결한 장비 구성 (저장된 것). 연결을 시작하지 않았으면 null.</summary>
    public LineProfile? Line { get; private set; }

    /// <summary>연결을 시작하거나 끊었다. 연결되어 있는 동안에는 0.2초마다 온다.</summary>
    public event Action? Changed;

    /// <summary>모든 Lot이 끝나서 Job이 끝났다.</summary>
    public event Action<JobRecord>? Finished;

    /// <summary>메시지 하나를 직접 보낼 연결. 이 장비에 연결하지 않았으면 InvalidOperationException.</summary>
    public HsmsConnection Connection(string equipment) =>
        Line?.Find(equipment) == null ? throw new InvalidOperationException($"{equipment}에 연결하지 않았습니다. Job / Lot이나 장비 설정 화면에서 연결하세요") : Host!.Connection(equipment);

    /// <summary>같은 곳에 연결하고 있는 장비의 이름, 없으면 null. 장비는 연결을 하나만 받으므로 새로 연결하기 전에 확인한다.</summary>
    public string? Find(LinkSettings link) => Line?.Equipments.Find(e => (e.Link.Mode, e.Link.IpAddress, e.Link.Port) == (link.Mode, link.IpAddress, link.Port))?.Name;

    /// <summary>기본 연결이 이 주소를 쓰고 있으면 알릴 말, 아니면 null.</summary>
    public string? Taken(LinkSettings link) => _basic.IsStarted && _basic.Connection.Options is var o && (o.Mode, o.IpAddress, o.Port) == (link.Mode, link.IpAddress, link.Port)
        ? $"기본 연결이 같은 주소를 쓰고 있습니다 ({link.IpAddress}:{link.Port}). 장비는 연결을 하나만 받으므로, 환경 설정 화면에서 [끊기]를 누른 뒤에 다시 하세요."
        : null;

    /// <summary>이 구성의 장비들과 이야기할 호스트 (아직 연결하지 않은 것). 장비가 먼저 보내는 메시지에는 기본 연결과 같은 회신을 한다.</summary>
    public LineHost CreateHost(LineProfile line) => new(line, _basic.HostReply);

    /// <summary>
    /// 이 장비 구성으로 연결되어 있게 한다: 연결 설정이 그대로면 리포트와 이벤트 설정만 다시 보내고, 아니면 끊고 새로 연결한다.
    /// 구성에 고칠 것이 없고 Job이 돌지 않아야 한다. 연결하지 못했으면 그 이유를 돌려준다.
    /// </summary>
    public async Task<string?> UseAsync(LineProfile line)
    {
        if (Line == line) return null;
        if (Host != null)
        {
            try
            {
                await ApplyAsync(line);
                return Host == null ? "연결을 끊었습니다" : null;
            }
            catch (InvalidOperationException) { await StopAsync(); }
        }
        if (line.Equipments.Select(e => Taken(e.Link)).FirstOrDefault(taken => taken != null) is { } taken) return taken;
        try
        {
            var host = CreateHost(line);
            host.Finished += record => Ui.Post(() => Finished?.Invoke(record));
            await host.ConnectAsync();
            (Host, Line) = (host, line);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException or InvalidOperationException) { return $"연결을 시작하지 못했습니다: {ex.Message}"; }
        _timer.Start();
        Changed?.Invoke();
        return null;
    }

    /// <summary>고쳐서 저장한 구성을 연결한 채로 적용한다. 장비마다 회신 한 줄. Job이 도는 중이거나 연결 설정이 달라졌으면 InvalidOperationException.</summary>
    public async Task<IReadOnlyList<string>> ApplyAsync(LineProfile line)
    {
        if (Host is not { } host) throw new InvalidOperationException("연결하지 않았습니다");
        var replies = await host.ApplyAsync(line);
        if (Host == host) Line = line;
        return replies;
    }

    public async Task StopAsync()
    {
        if (Host is not { } host) return;
        (Host, Line) = (null, null);
        _timer.Stop();
        Changed?.Invoke();
        await host.DisposeAsync(); // sends Separate.req to every equipment
    }
}
