using System.Collections;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem;
using SecsGem.Simulation;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>표에 보일 종류.</summary>
public enum IdFilter
{
    All,
    SV,
    DV,
    EC,
    CE,
    Alarm,
}

/// <summary>"SVID / ECID / CEID": 장비의 SV, DV, EC, 이벤트, 알람 목록과 값을 읽고, 기준 목록(CSV)이 있으면 비교한다. 장비의 설정은 바꾸지 않는다.</summary>
public sealed partial class IdListViewModel : ObservableObject
{
    readonly ProjectStore _store;
    readonly IDialogs _dialogs;
    List<IdLine> _lines = new(); // 장비가 알려 준 줄과 기준에만 있는 줄 모두. 표에는 그 가운데 고른 것만 보일 수 있다
    IdList _list = new();
    IReadOnlyList<IdRow>? _reference;
    string? _from; // 마지막으로 읽은 곳
    bool _isLost; // 마지막으로 읽을 때 연결이 없었다
    CancellationTokenSource? _stop, _repeat;

    /// <summary>표에 보일 줄: 이 종류만, 고칠 것이 있는 줄만, 값이 한 번이라도 바뀐 줄만, ID나 이름이나 판정에 이 글이 있는 줄만.</summary>
    [ObservableProperty] IdFilter filter;
    [ObservableProperty] bool onlyProblems;
    [ObservableProperty] bool onlyChanged;
    [ObservableProperty] string searchText = "";

    [ObservableProperty] IdLine? selected;

    /// <summary>받지 못한 것과 그 까닭.</summary>
    [ObservableProperty] string problems = "";

    [ObservableProperty] string summary = "";

    /// <summary>마지막으로 읽은 시각. 오래 걸리면 "읽는 중 1,200 / 5,000".</summary>
    [ObservableProperty] string status = "";

    /// <summary>기준 목록 파일의 이름. 열지 않았으면 빈 글자.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloseReferenceCommand))]
    string referenceName = "";

    /// <summary>[값 묻기]의 종류와 ID. 예: 1, 2, 10-20</summary>
    [ObservableProperty] IdKind askKind;
    [ObservableProperty] string askIds = "";

    /// <summary>계속 읽을 때의 간격(초).</summary>
    [ObservableProperty] int seconds;

    /// <summary>[계속 읽기]</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReadCommand), nameof(ReadValuesCommand), nameof(AskCommand), nameof(StopCommand), nameof(OpenReferenceCommand), nameof(CloseReferenceCommand), nameof(ExportCommand))]
    bool isRepeating;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReadCommand), nameof(ReadValuesCommand), nameof(AskCommand), nameof(StopCommand), nameof(OpenReferenceCommand), nameof(CloseReferenceCommand), nameof(ExportCommand))]
    bool isReading;

    public IdListViewModel(SendTarget target, ValuesViewModel values, ProjectStore store, IDialogs dialogs)
    {
        Target = target;
        Values = values;
        _store = store;
        _dialogs = dialogs;
        seconds = store.Settings.ListSeconds;
        if (store.Settings.ReferenceList.Length > 0 && File.Exists(ReferencePath)) LoadReference(tell: false);
        Show();
    }

    public SendTarget Target { get; }

    /// <summary>"SV, EC 여러 개 확인" 창. ID 형식은 이 화면도 그 창의 것을 쓴다: 같은 장비에 묻는다.</summary>
    public ValuesViewModel Values { get; }

    public ShownLines<IdLine> Lines { get; } = new();

    public IReadOnlyList<IdKind> AskKinds { get; } = new[] { IdKind.SV, IdKind.EC };

    string ReferencePath => Path.Combine(_store.Root, _store.Settings.ReferenceList); // 프로젝트 폴더 안의 파일은 그 안에서의 경로로 적는다: 폴더를 옮겨도 찾는다

    // 계속 읽는 동안에는 눌러도 된다: 단추들이 몇 초마다 깜박이지 않는다
    bool IsIdle() => !IsReading || IsRepeating;

    bool HasReference() => IsIdle() && ReferenceName.Length > 0;

    /// <summary>[목록 읽기]: 목록 다섯 가지와 SV, EC의 값. 목록을 알려 주지 않는 장비에는 기준에 있는 ID로 값을 묻는다.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    Task Read() => RunAsync(async (connection, list, stop) =>
    {
        Status = "읽는 중";
        if (_reference != null) LoadReference(tell: true); // 엑셀에서 고쳐 저장했을 수 있다
        await list.ReadAsync(connection, stop);
        foreach (var row in _reference ?? Array.Empty<IdRow>())
            if (!list.Listed.Contains(row.Kind) && row.Kind is IdKind.SV or IdKind.EC) list.Get(row.Kind, row.Id);
        await AskValuesAsync(connection, list, list.Rows, stop);
    }, new IdList());

    [RelayCommand(CanExecute = nameof(IsIdle))]
    Task ReadValues() => RunAsync((connection, list, stop) => AskValuesAsync(connection, list, list.Rows, stop), _list);

    async partial void OnIsRepeatingChanged(bool value)
    {
        _repeat?.Cancel();
        if (value) await ValueReading.RepeatAsync(ReadAgainAsync, () => Seconds, (_repeat = new CancellationTokenSource()).Token);
    }

    // [계속 읽기]의 한 바퀴. 목록이 없거나 보낼 곳을 바꿨으면 목록부터 읽는다
    async Task ReadAgainAsync(bool first)
    {
        if (IsReading) return;
        if (_list.Rows.Count == 0 || _from != Target.Name) await Read();
        else
        {
            // 없거나 거절당한 ID는 다시 묻지 않는다: ID마다 따로 묻게 된다. [값 다시 읽기]를 누르거나, 장비를 고치고 다시 연결하면 묻는다
            bool all = first || _isLost;
            await RunAsync((connection, list, stop) => AskValuesAsync(connection, list, list.Rows.Where(row => all || row is { Problem: null, Exists: not false }), stop), _list);
        }
        if (!IsRepeating || _isLost || _list.Rows.Any(CanAsk)) return;
        IsRepeating = false; // 목록을 주지 않는 장비에 몇 초마다 다시 묻지 않는다
        Problems = string.Join(Environment.NewLine, _list.Problems.Append("계속 읽을 SV와 EC가 없습니다. 장비가 목록을 주지 않으면 아래에서 ID로 묻거나 기준 목록을 엽니다"));
    }

    /// <summary>[값 묻기]: 목록에 없거나 목록을 알려 주지 않는 장비의 ID도 적어서 묻는다.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    async Task Ask()
    {
        var rows = IdList.ParseIds(AskIds).Select(id => _list.Get(AskKind, id)).Distinct().ToList();
        if (rows.Count == 0) return;
        (Filter, OnlyProblems, OnlyChanged, SearchText) = (IdFilter.All, false, false, "");
        Show();
        Selected = _lines.Find(line => line.Row == rows[0]);
        await RunAsync((connection, list, stop) => AskValuesAsync(connection, list, rows, stop), _list);
    }

    bool CanStop() => IsReading || IsRepeating;

    [RelayCommand(CanExecute = nameof(CanStop))]
    void Stop()
    {
        IsRepeating = false;
        if (IsReading) _stop!.Cancel();
    }

    /// <summary>[SV, EC 여러 개 확인]</summary>
    [RelayCommand]
    void OpenValues() => Values.Open(Target.Name);

    /// <summary>표에서 고른 SV와 EC를 그 창에 넣고 연다.</summary>
    [RelayCommand]
    void AddToValues(IList lines)
    {
        Values.Add(lines.Cast<IdLine>().Select(line => line.Row));
        OpenValues();
    }

    static bool CanAsk(IdRow row) => row.Kind is IdKind.SV or IdKind.EC;

    Task AskValuesAsync(HsmsConnection connection, IdList list, IEnumerable<IdRow> rows, CancellationToken stop)
    {
        var there = _lines.ToDictionary(line => line.Row);
        var lines = rows.Where(CanAsk).Select(row => there.GetValueOrDefault(row) ?? new IdLine(row)).ToList();
        return ValueReading.ShowAsync(lines, told => list.ReadValuesAsync(connection, lines.Select(line => line.Row), stop, told), done =>
        {
            Status = $"읽는 중 {done:N0} / {lines.Count:N0}";
            if (list == _list) Show(); // 새 목록은 다 읽은 뒤에 보인다
        });
    }

    async Task RunAsync(Func<HsmsConnection, IdList, CancellationToken, Task> read, IdList list)
    {
        if (IsReading) _stop!.Cancel(); // 계속 읽는 사이에 눌렀다: 그 바퀴를 그만둔다
        while (IsReading) await Task.Delay(20);
        using var stop = _stop = new CancellationTokenSource();
        IsReading = true;
        _from = Target.Name;
        _isLost = false;
        list.Problems.Clear();
        list.IdFormat = Values.IdFormat;
        try
        {
            await read(Target.Connection, list, stop.Token);
            Status = $"{DateTime.Now:HH:mm:ss}에 읽음";
        }
        catch (OperationCanceledException) { Status = "중지함"; }
        catch (Exception ex) when (ex is SecsException or InvalidOperationException or FormatException)
        {
            Status = "";
            _isLost = true;
            list.Problems.Add(ex is SecsException ? $"연결되어 있지 않거나 끊겼습니다 ({ex.Message})" : ex.Message);
        }
        _list = list;
        IsReading = false;
        Problems = string.Join(Environment.NewLine, list.Problems);
        Show();
    }

    /// <summary>[열기]: 고객사 사양이나 지난번에 내보낸 목록. 다음에 켤 때도 이 파일과 비교한다.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    void OpenReference()
    {
        if (_dialogs.OpenFile("표 (*.csv, *.txt)|*.csv;*.txt|모든 파일|*.*", _store.Root) is not { } file) return;
        string relative = Path.GetRelativePath(_store.Root, file);
        string before = _store.Settings.ReferenceList;
        _store.Settings.ReferenceList = relative.StartsWith("..") ? file : relative;
        if (LoadReference(tell: true)) SaveSettings();
        else _store.Settings.ReferenceList = before;
        Show();
    }

    [RelayCommand(CanExecute = nameof(HasReference))]
    void CloseReference()
    {
        _reference = null;
        ReferenceName = _store.Settings.ReferenceList = "";
        SaveSettings();
        Show();
    }

    bool LoadReference(bool tell)
    {
        try
        {
            _reference = IdList.Parse(CsvFile.ReadText(ReferencePath));
            ReferenceName = Path.GetFileName(ReferencePath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            if (tell) _dialogs.Info($"기준 목록을 읽지 못했습니다: {ReferencePath}\n\n{ex.Message}");
            return false;
        }
    }

    void SaveSettings()
    {
        try { _store.SaveSettings(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _dialogs.Info($"설정을 저장하지 못했습니다: {ex.Message}"); }
    }

    /// <summary>[CSV로 내보내기]: 목록 전체와 판정. 그대로 기준 목록으로 열 수 있다.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    void Export()
    {
        var csv = new CsvFile();
        csv.Line(IdList.Columns.Concat(new[] { "판정", "이전 값", "바뀐 시각" }).ToArray<object?>());
        foreach (var line in _lines) csv.Line(line.Row.Cells.Concat(new[] { line.Note, line.Previous, $"{line.ChangedAt:HH:mm:ss}" }).ToArray<object?>());
        csv.Save(_dialogs, $"목록 {DateTime.Now:yyyyMMdd HHmm}.csv");
    }

    // 판정을 다시 하고 표를 맞춘다. 같은 줄은 그대로 쓴다
    void Show()
    {
        var there = _lines.ToDictionary(line => line.Row);
        _lines = _list.Check(_reference).Select(check =>
        {
            if (!there.TryGetValue(check.Row, out var line)) (line = new IdLine(check.Row)).Show();
            (line.Passed, line.Note) = (check.Passed, check.Note);
            return line;
        }).OrderBy(line => line.Row.Kind).ThenBy(line => line.Order).ToList();
        ShowLines();
        Summary = Counts(_lines.GroupBy(line => line.Kind).Select(kind => (kind.Key, kind.Count()))) + "    "
                  + Counts(_lines.Where(line => line.Note.Length > 0).GroupBy(line => line.Passed == false ? "문제" : line.Note).Select(note => (note.Key, note.Count())));

        static string Counts(IEnumerable<(string Text, int Count)> parts) => string.Join(", ", parts.Select(part => $"{part.Text} {part.Count}"));
    }

    void ShowLines()
    {
        string search = SearchText.Trim();
        Lines.Fit(_lines.Where(line => (Filter == IdFilter.All || $"{Filter}" == $"{line.Row.Kind}") && (!OnlyProblems || line.Passed == false) && (!OnlyChanged || line.ChangedAt != null)
                                       && (search.Length == 0 || $"{line.Row.Id} {line.Row.Name} {line.Note}".Contains(search, StringComparison.OrdinalIgnoreCase))).ToList());
    }

    partial void OnFilterChanged(IdFilter value) => ShowLines();

    partial void OnOnlyProblemsChanged(bool value) => ShowLines();

    partial void OnOnlyChangedChanged(bool value) => ShowLines();

    partial void OnSearchTextChanged(string value) => ShowLines();

    partial void OnSecondsChanged(int value)
    {
        _store.Settings.ListSeconds = value;
        SaveSettings();
    }
}
