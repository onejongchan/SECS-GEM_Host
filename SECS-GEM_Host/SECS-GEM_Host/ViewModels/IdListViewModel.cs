using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Windows.Data;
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

/// <summary>표의 한 줄: 장비가 알려 준 것(없으면 기준에 적힌 것)과 판정.</summary>
public sealed record IdLine(IdRow Row, bool? Passed, string Note)
{
    public string Kind => IdList.KindText(Row.Kind);

    /// <summary>ID 열의 정렬: 번호는 번호 순서대로.</summary>
    public (ulong, string) Order => OrderOf(Row.Id);

    internal static (ulong, string) OrderOf(string id) => (ulong.TryParse(id, out ulong number) ? number : ulong.MaxValue, id);
}

/// <summary>"SVID / ECID / CEID": 장비의 SV, DV, EC, 이벤트, 알람 목록과 값을 읽고, 기준 목록(CSV)이 있으면 비교한다. 장비의 설정은 바꾸지 않는다.</summary>
public sealed partial class IdListViewModel : ObservableObject
{
    readonly ProjectStore _store;
    readonly IDialogs _dialogs;
    readonly List<IdLine> _lines = new();
    IdList _list = new();
    IReadOnlyList<IdRow>? _reference;
    CancellationTokenSource? _stop;

    [ObservableProperty] IdFilter filter;
    [ObservableProperty] bool onlyProblems;
    [ObservableProperty] string searchText = "";

    /// <summary>받지 못한 것과 그 까닭.</summary>
    [ObservableProperty] string problems = "";

    [ObservableProperty] string summary = "";

    /// <summary>기준 목록 파일의 이름. 열지 않았으면 빈 글자.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloseReferenceCommand))]
    string referenceName = "";

    /// <summary>[값 묻기]의 종류와 ID. 예: 1, 2, 10-20</summary>
    [ObservableProperty] IdKind askKind;
    [ObservableProperty] string askIds = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReadCommand), nameof(ReadValuesCommand), nameof(AskCommand), nameof(StopCommand), nameof(OpenReferenceCommand), nameof(CloseReferenceCommand), nameof(ExportCommand))]
    bool isReading;

    public IdListViewModel(SendTarget target, ValuesViewModel values, ProjectStore store, IDialogs dialogs)
    {
        Target = target;
        Values = values;
        _store = store;
        _dialogs = dialogs;
        Lines = new ListCollectionView(_lines) { Filter = IsShown };
        if (store.Settings.ReferenceList.Length > 0 && File.Exists(ReferencePath)) LoadReference(tell: false);
        Show();
    }

    public SendTarget Target { get; }

    /// <summary>"SV, EC 여러 개 확인" 창. ID 형식은 이 화면도 그 창의 것을 쓴다: 같은 장비에 묻는다.</summary>
    public ValuesViewModel Values { get; }

    public ListCollectionView Lines { get; }

    public IReadOnlyList<IdKind> AskKinds { get; } = new[] { IdKind.SV, IdKind.EC };

    string ReferencePath => Path.Combine(_store.Root, _store.Settings.ReferenceList); // 프로젝트 폴더 안의 파일은 그 안에서의 경로로 적는다: 폴더를 옮겨도 찾는다

    bool IsIdle() => !IsReading;

    bool HasReference() => IsIdle() && ReferenceName.Length > 0;

    /// <summary>[목록 읽기]: 목록 다섯 가지와 SV, EC의 값. 목록을 알려 주지 않는 장비에는 기준에 있는 ID로 값을 묻는다.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    Task Read() => RunAsync(async (list, stop) =>
    {
        if (_reference != null) LoadReference(tell: true); // 엑셀에서 고쳐 저장했을 수 있다
        await list.ReadAsync(Target.Connection, stop);
        foreach (var row in _reference ?? Array.Empty<IdRow>())
            if (!list.Listed.Contains(row.Kind) && row.Kind is IdKind.SV or IdKind.EC) list.Get(row.Kind, row.Id);
        await AskValuesAsync(list, list.Rows.ToList(), stop);
    }, new IdList());

    [RelayCommand(CanExecute = nameof(IsIdle))]
    Task ReadValues() => RunAsync((list, stop) => AskValuesAsync(list, list.Rows.ToList(), stop), _list);

    /// <summary>[값 묻기]: 목록에 없거나 목록을 알려 주지 않는 장비의 ID도 적어서 묻는다.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    async Task Ask()
    {
        var ids = IdList.ParseIds(AskIds).ToList();
        if (ids.Count == 0) return;
        (Filter, OnlyProblems, SearchText) = (IdFilter.All, false, "");
        var rows = ids.Select(id => _list.Get(AskKind, id)).ToList();
        await RunAsync((list, stop) => AskValuesAsync(list, rows, stop), _list);
        Lines.MoveCurrentTo(_lines.Find(line => line.Row == rows[0]));
    }

    [RelayCommand(CanExecute = nameof(IsReading))]
    void Stop() => _stop?.Cancel();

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

    Task AskValuesAsync(IdList list, IReadOnlyList<IdRow> rows, CancellationToken stop)
    {
        int done = 0, all = rows.Count(row => row.Kind is IdKind.SV or IdKind.EC);
        var clock = Stopwatch.StartNew();
        return list.ReadValuesAsync(Target.Connection, rows, stop, new Progress<IReadOnlyList<IdRow>>(read =>
        {
            done += read.Count;
            if (!IsReading || clock.ElapsedMilliseconds < 500) return;
            Summary = $"읽는 중 {done:N0} / {all:N0}";
            clock.Restart();
        }));
    }

    async Task RunAsync(Func<IdList, CancellationToken, Task> read, IdList list)
    {
        using var stop = _stop = new CancellationTokenSource();
        IsReading = true;
        Summary = "읽는 중";
        list.Problems.Clear();
        list.IdFormat = Values.IdFormat;
        try { await read(list, stop.Token); }
        catch (OperationCanceledException) { list.Problems.Add("중지했습니다"); }
        catch (Exception ex) when (ex is SecsException or InvalidOperationException or FormatException) { list.Problems.Add(ex is SecsException ? $"연결되어 있지 않거나 끊겼습니다 ({ex.Message})" : ex.Message); }
        _list = list;
        IsReading = false;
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
        csv.Line(IdList.Columns.Append("판정").ToArray<object?>());
        foreach (var line in _lines) csv.Line(line.Row.Cells.Append(line.Note).ToArray<object?>());
        csv.Save(_dialogs, $"목록 {DateTime.Now:yyyyMMdd HHmm}.csv");
    }

    // 판정을 다시 하고 표를 새로 그린다. 정렬과 고른 종류는 그대로 둔다
    void Show()
    {
        _lines.Clear();
        _lines.AddRange(_list.Check(_reference).Select(check => new IdLine(check.Row, check.Passed, check.Note)).OrderBy(line => line.Row.Kind).ThenBy(line => line.Order));
        Lines.Refresh();
        Problems = string.Join(Environment.NewLine, _list.Problems);
        Summary = Counts(_lines.GroupBy(line => line.Kind).Select(kind => (kind.Key, kind.Count()))) + "    "
                  + Counts(_lines.Where(line => line.Note.Length > 0).GroupBy(line => line.Passed == false ? "문제" : line.Note).Select(note => (note.Key, note.Count())));

        static string Counts(IEnumerable<(string Text, int Count)> parts) => string.Join(", ", parts.Select(part => $"{part.Text} {part.Count}"));
    }

    partial void OnFilterChanged(IdFilter value) => Lines.Refresh();

    partial void OnOnlyProblemsChanged(bool value) => Lines.Refresh();

    partial void OnSearchTextChanged(string value) => Lines.Refresh();

    bool IsShown(object item)
    {
        var line = (IdLine)item;
        return (Filter == IdFilter.All || $"{Filter}" == $"{line.Row.Kind}") && (!OnlyProblems || line.Passed == false)
               && $"{line.Row.Id} {line.Row.Name} {line.Note}".Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
