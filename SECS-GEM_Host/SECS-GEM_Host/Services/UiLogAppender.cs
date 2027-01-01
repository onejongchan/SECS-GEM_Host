using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using log4net.Appender;
using log4net.Core;
using SecsGem.Simulation.Scenarios;

namespace SECS_GEM_Host.Services;

/// <summary>log4net → 화면의 통신 로그. 라이브러리 로그(연결 상태, SEND/RECV SML, 오류)와 앱 로그가 파일과 같은 길로 화면에 나온다.</summary>
public sealed class UiLogAppender : AppenderSkeleton
{
    // 메시지마다 따로 센다: 값을 되풀이해 읽는 S1F3 수천 줄이 어쩌다 오는 S6F11을 밀어내지 않는다. 전체는 파일에 있다
    const int MaxOfKind = 2_000, MaxCharsOfKind = 5_000_000;

    readonly SecsSession _session;
    readonly LineSession _line;
    readonly ConcurrentQueue<LogEntry> _waiting = new();
    readonly Dictionary<(byte Stream, byte Function), Queue<LogEntry>> _kinds = new(); // 알림은 S0F0
    string _hidden = "";
    int _isPosted;

    public UiLogAppender(SecsSession session, LineSession line) => (_session, _line) = (session, line);

    public ObservableCollection<LogEntry> Entries { get; } = new();

    /// <summary>줄이 더해졌거나 지워졌다. 한꺼번에 온 줄은 한 번만 알린다.</summary>
    public event Action? Changed;

    /// <summary>보이지 않을 메시지들. 예: S1F3, S6. 로그를 보는 곳들이 함께 쓴다.</summary>
    public string Hidden
    {
        get => _hidden;
        set
        {
            if (_hidden == value) return;
            _hidden = value;
            HiddenChanged?.Invoke();
        }
    }

    public event Action? HiddenChanged;

    public void Clear()
    {
        Entries.Clear();
        _kinds.Clear();
        Changed?.Invoke();
    }

    // 라이브러리는 소켓 스레드에서 로그를 남긴다: 바인딩된 컬렉션은 UI 스레드에서 바꾼다. 값을 수천 개 읽으면 메시지가 한꺼번에 수백 개 온다: 0.1초씩 모아서 보인다
    protected override void Append(LoggingEvent e)
    {
        _waiting.Enqueue(new LogEntry(e.TimeStamp, e.Level?.Name ?? "", $"{e.RenderedMessage}{Environment.NewLine}{e.GetExceptionString()}".TrimEnd()));
        if (Interlocked.Exchange(ref _isPosted, 1) == 0) Task.Delay(100).ContinueWith(_ => Ui.Post(Show), TaskScheduler.Default);
    }

    void Show()
    {
        Interlocked.Exchange(ref _isPosted, 0);
        while (_waiting.TryDequeue(out var entry)) Add(entry);
        Changed?.Invoke();
    }

    void Add(LogEntry entry)
    {
        // 연결의 알림은 다른 연결의 줄이 사이에 있어도 이어서 센다. 앱의 알림(보내기 실패)은 누를 때마다 새로 보여야 한다
        var last = entry.Link.Length > 0 ? Entries.LastOrDefault(e => e.Link == entry.Link) : Entries.LastOrDefault();
        if (last?.Repeat(entry) == true) return;
        var equipment = _line.Line?.Equipments.Find(e => $"{e.Link.Mode} {e.Link.IpAddress}:{e.Link.Port}" == entry.Link)?.Name;
        var basic = _session.Connection.Options;
        entry.Place = equipment ?? (entry.Link == $"{basic.Mode} {basic.IpAddress}:{basic.Port}" ? "기본 연결" : entry.Link);
        if (entry.IsMessage) entry.Direction = entry.Sent == (equipment != null || _session.Role == ScenarioRole.Host) ? "H → E" : "H ← E";
        if (entry.IsMessage && entry.Function % 2 == 0)
            Entries.LastOrDefault(e => e.Wait && e.SystemBytes == entry.SystemBytes && e.Sent != entry.Sent && e.Link == entry.Link)?.Replied(entry);
        Entries.Add(entry);

        if (!_kinds.TryGetValue((entry.Stream, entry.Function), out var kind)) _kinds[(entry.Stream, entry.Function)] = kind = new();
        kind.Enqueue(entry);
        while (kind.Count > MaxOfKind || kind.Count > 1 && kind.Sum(e => (long)e.Text.Length) > MaxCharsOfKind) Entries.Remove(kind.Dequeue());
    }
}
