using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>[로그에서] 창: 통신 로그에서 읽은 메시지 가운데 시나리오로 만들 것을 고른다. 로그에 연결이 여럿이면 하나씩 본다.</summary>
public sealed partial class LogViewModel : ObservableObject
{
    /// <summary>고를 수 있는 메시지 수. 로그의 메시지가 이보다 많으면 처음에는 아무것도 고르지 않는다.</summary>
    const int Most = 250;

    readonly IReadOnlyList<string> _files;
    readonly Func<SecsMessage, SecsMessage> _answer;
    CommLog? _log;
    DateTime _day; // 날짜가 없는 로그의 날짜
    List<ExchangeRow> _rows = new();
    bool _picked;   // 사용자가 고르기 시작했다: 역할을 바꿔도 고른 것을 그대로 둔다
    bool _checking; // 여러 줄을 한꺼번에 바꾸는 중

    /// <summary>표가 나오기 전까지: 읽는 중이거나 읽지 못한 까닭.</summary>
    [ObservableProperty] string status = "로그를 읽는 중";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConnections))]
    IReadOnlyList<Option<string>> connections = Array.Empty<Option<string>>();

    [ObservableProperty] string? connection;

    /// <summary>방향이 SEND, RECV처럼 로그를 쓴 쪽에서 본 것이라 누가 썼는지 알아야 한다.</summary>
    [ObservableProperty] bool isRelative;

    [ObservableProperty] ScenarioRole writer;
    [ObservableProperty] ScenarioRole role;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MakeCommand))]
    string name;

    /// <summary>낱말이 모두 들어 있는 줄만 보인다. 본문의 값도 찾는다.</summary>
    [ObservableProperty] string search = "";

    [ObservableProperty] ICollectionView? rows;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Sml))]
    ExchangeRow? selected;

    [ObservableProperty] string counts = "";

    /// <param name="files">로그 파일. 여럿이면 이어서 읽는다.</param>
    /// <param name="role">만들 시나리오의 역할 (창에서 바꿀 수 있다).</param>
    /// <param name="answer">Host 역할이 시나리오 없이도 하는 회신.</param>
    public LogViewModel(IReadOnlyList<string> files, ScenarioRole role, Func<SecsMessage, SecsMessage> answer)
    {
        (_files, this.role, _answer) = (files, role, answer);
        name = $"{Path.GetFileNameWithoutExtension(files[0])} 로그";
    }

    /// <summary>[만들기]를 끝냈다: 창을 닫고 <see cref="Made"/>를 넣는다.</summary>
    public event Action? Done;

    /// <summary>[만들기]로 만든 시나리오.</summary>
    public LogScenario? Made { get; private set; }

    public string Title => $"{Source}에서 시나리오 만들기";

    public bool HasConnections => Connections.Count > 1;

    public IReadOnlyList<Option<ScenarioRole>> Writers { get; } = Enum.GetValues<ScenarioRole>().Select(side => new Option<ScenarioRole>(side, Options.RoleText(side))).ToArray();

    public IReadOnlyList<Option<ScenarioRole>> Roles => Options.Roles;

    /// <summary>고른 줄의 메시지와 회신.</summary>
    public string Sml => Selected?.Sml ?? "";

    /// <summary>보이는 줄을 모두 골랐는가 (일부면 null). 바꾸면 보이는 줄을 모두 바꾼다. 비고가 있는 줄은 세지도 넣지도 않는다.</summary>
    public bool? AllChosen
    {
        get
        {
            var shown = Shown().Where(row => row.Note.Length == 0).ToList();
            int chosen = shown.Count(row => row.IsChosen);
            return chosen == 0 ? false : chosen == shown.Count ? true : null;
        }
        set => Set(Shown().Where(row => value == false || row.Note.Length == 0), value == true);
    }

    string Source => Path.GetFileName(_files[0]) + (_files.Count > 1 ? $" 외 {_files.Count - 1}개" : "");

    /// <summary>파일을 읽어 표를 채운다.</summary>
    public async Task ReadAsync()
    {
        try { _log = await Task.Run(() => CommLog.Read(_files.Select(CsvFile.ReadText))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException) // 글자 10억 개가 넘는 로그
        {
            Status = $"로그를 읽지 못했습니다: {ex.Message}";
            return;
        }
        if (_log.Primaries.Count == 0)
        {
            Status = "메시지를 찾지 못했습니다. S6F11 같은 이름과 <L <A \"...\">>처럼 쓴 SML 본문이 글자로 적힌 로그여야 합니다.";
            return;
        }
        // 날짜가 없으면 파일을 마지막으로 쓴 날로 본다. 그 뒤의 시각이 되면 하루 전에 쓴 것이다
        var written = File.GetLastWriteTime(_files[^1]);
        _day = _log.Primaries[^1].Time?.TimeOfDay > written.TimeOfDay ? written.Date.AddDays(-1) : written.Date;
        var links = _log.Primaries.GroupBy(m => m.Connection).OrderByDescending(link => link.Count()).ToList();
        Connections = links.Select(link => new Option<string>(link.Key, $"{(link.Key.Length > 0 ? link.Key : "적혀 있지 않음")} ({link.Count()}개)")).ToList();
        Connection = links[0].Key;
        Status = "";
    }

    /// <summary>여러 줄을 함께 바꾼다. 누른 줄(맨 앞)은 늘 바꾸고, 나머지는 비고가 없는 것만 넣는다.</summary>
    [RelayCommand]
    void Check(IList clicked)
    {
        var chosen = clicked.Cast<ExchangeRow>().ToList();
        bool value = !chosen[0].IsChosen;
        Set(chosen.Where((row, i) => i == 0 || !value || row.Note.Length == 0), value);
    }

    [RelayCommand(CanExecute = nameof(CanMake))]
    void Make()
    {
        var chosen = _rows.Where(row => row.IsChosen).Select(row => row.Primary).ToList();
        Made = new LogScenario(Name.Trim(), Role, Writer, chosen, _answer, _log!.EventNames, _day);
        var (record, scenario) = (Made.Record, Made.Scenario);
        record.Summary = Source + (chosen[0].Time == null ? "" : $", {record.Started:yyyy-MM-dd HH:mm:ss} ~ {record.Started.AddSeconds(record.Seconds):HH:mm:ss}");
        scenario.Description = $"통신 로그 {record.Summary}";
        Done?.Invoke();
    }

    bool CanMake() => Name.Trim().Length > 0 && _rows.Count(row => row.IsChosen) is > 0 and <= Most;

    // 방향과 비고는 로그를 쓴 쪽과 역할에 따라 달라서 줄을 새로 만든다
    void Fill(IReadOnlyList<LogMessage> primaries)
    {
        var picked = _picked ? _rows.Where(row => row.IsChosen).Select(row => row.Primary).ToHashSet() : null;
        bool dated = primaries[0].Time?.Date != primaries[^1].Time?.Date;
        _rows = primaries.Select(m => new ExchangeRow(m, Role, Writer, _log!.EventNames, dated, Changed)).ToList();
        bool few = _rows.Count(row => row.Note.Length == 0) <= Most;
        _checking = true;
        foreach (var row in _rows) row.IsChosen = row.IsUsable && (picked?.Contains(row.Primary) ?? few && row.Note.Length == 0);
        _checking = false;
        var selected = Selected?.Primary;
        Rows = new ListCollectionView(_rows) { Filter = IsShown };
        Selected = _rows.Find(row => row.Primary == selected);
        Count();
    }

    void Set(IEnumerable<ExchangeRow> rows, bool value)
    {
        _checking = true;
        foreach (var row in rows.Where(row => row.IsUsable).ToList()) row.IsChosen = value;
        _checking = false;
        Changed();
    }

    void Changed()
    {
        if (_checking) return;
        _picked = true;
        Count();
    }

    void Count()
    {
        int chosen = _rows.Count(row => row.IsChosen);
        Counts = $"메시지 {_rows.Count}개, 고른 것 {chosen}개" + (chosen > Most ? $" ({Most}개까지 만들 수 있습니다)" : "");
        OnPropertyChanged(nameof(AllChosen));
        MakeCommand.NotifyCanExecuteChanged();
    }

    IEnumerable<ExchangeRow> Shown() => Rows?.Cast<ExchangeRow>() ?? Enumerable.Empty<ExchangeRow>();

    bool IsShown(object row) => Search.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(((ExchangeRow)row).Has);

    partial void OnSearchChanged(string value)
    {
        Rows?.Refresh();
        OnPropertyChanged(nameof(AllChosen));
    }

    partial void OnConnectionChanged(string? value)
    {
        var primaries = _log!.Primaries.Where(m => m.Connection == value).ToList();
        if (primaries.Count == 0) return;
        (_picked, _rows) = (false, new());
        IsRelative = primaries.Any(m => m.IsRelative);
        Writer = CommLog.GuessWriter(primaries) ?? ScenarioRole.Host;
        Fill(primaries);
    }

    partial void OnWriterChanged(ScenarioRole value) => Refill();

    partial void OnRoleChanged(ScenarioRole value) => Refill();

    void Refill()
    {
        if (_rows.Count > 0) Fill(_rows.Select(row => row.Primary).ToList());
    }
}

/// <summary>로그에서 주고받은 메시지 하나와 그 회신.</summary>
public sealed partial class ExchangeRow : ObservableObject
{
    readonly Action _changed;
    string? _text;

    /// <summary>시나리오에 넣는다.</summary>
    [ObservableProperty] bool isChosen;

    public ExchangeRow(LogMessage primary, ScenarioRole role, ScenarioRole writer, IReadOnlyDictionary<string, string> events, bool dated, Action changed)
    {
        (Primary, _changed) = (primary, changed);
        Time = primary.Time?.ToString(dated ? "MM-dd HH:mm:ss.fff" : "HH:mm:ss.fff") ?? "";
        Direction = primary.IsFromEquipment(writer) switch { false => "H → E", true => "H ← E", _ => "" };
        Subject = LogScenario.Subject(primary.Message, events);
        Reply = primary.Reply?.Message is { } reply ? $"{reply.Name} {LogScenario.Subject(reply, events)}".TrimEnd() : "";
        Note = LogScenario.Doubt(primary, role, writer);
        IsUsable = LogScenario.IsUsable(primary, writer);
    }

    public LogMessage Primary { get; }

    public string Time { get; }

    /// <summary>SEMI 문서처럼 호스트(H)와 장비(E)로 쓴 방향.</summary>
    public string Direction { get; }

    public string Message => Primary.Message.Name + (Primary.Message.ReplyExpected ? " W" : "");

    /// <summary>같은 메시지끼리 가르는 값 (예: CEID 315 Lot End).</summary>
    public string Subject { get; }

    public string Data => ScenarioText.Summary(Primary.Message);

    public string Reply { get; }

    /// <summary>처음에 고르지 않은 까닭.</summary>
    public string Note { get; }

    /// <summary>본문을 읽지 못했거나 보낸 쪽을 모르면 고를 수 없다.</summary>
    public bool IsUsable { get; }

    /// <summary>메시지와 회신의 SML. 읽지 못했으면 로그의 어디인지.</summary>
    public string Sml => string.Join("\n\n", new[] { Primary, Primary.Reply }.OfType<LogMessage>()
        .Select(m => m.Problem.Length > 0 ? $"{m.Message.Name}: 로그의 {m.Line}번째 줄, {m.Problem}" : m.Message.ToString()));

    public bool Has(string word) => (_text ??= $"{Time} {Direction} {Message} {Subject} {Reply} {Note}\n{Sml}").Contains(word, StringComparison.OrdinalIgnoreCase);

    partial void OnIsChosenChanged(bool value) => _changed();
}
