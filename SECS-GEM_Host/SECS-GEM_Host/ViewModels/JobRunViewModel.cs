using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using SecsGem.Simulation.Lots;
using SecsGem.Simulation.Scenarios;

namespace SECS_GEM_Host.ViewModels;

/// <summary>
/// 진행 화면: Lot 표, Strip마다 단계가 온 시각, Tray, 문제, 통신 로그. 실행 중이면 바뀔 때마다 다시 읽고, 지난 결과면 한 번 채운다.
/// 단계와 장비는 실행할 때의 장비 구성에서 읽는다. 함께 도는 Lot을 한 표에 보여서 장비마다 지금 어느 Lot에 있는지 보인다.
/// </summary>
public sealed partial class JobRunViewModel : ObservableObject
{
    const string All = "(전체)";
    readonly ObservableCollection<StripRow> _strips = new();
    readonly ObservableCollection<TrayRow> _trays = new();
    readonly ObservableCollection<LineProblem> _problems = new();
    readonly ObservableCollection<LineLogRow> _log = new();
    JobRecord? _record;
    IReadOnlyList<LineEntry>? _source; // 지금 보이는 통신 로그
    IReadOnlyList<string> _equipments = Array.Empty<string>(); // 장비 열의 장비
    object? _subject; // 오른쪽에 본문이나 단계, Map을 보이는 줄

    [ObservableProperty] bool hasRecord;

    /// <summary>이 실행의 장비 구성: 부르는 이름을 여기서 읽는다.</summary>
    [ObservableProperty] LineProfile line = new();

    /// <summary>Lot 표의 장비 열: Strip마다 하는 일이 있는 장비만. 예: SAW Strip</summary>
    [ObservableProperty] IReadOnlyList<string> equipmentHeaders = Array.Empty<string>();

    [ObservableProperty] bool hasStrips;
    [ObservableProperty] bool hasTrays;
    [ObservableProperty] bool hasUnits;
    [ObservableProperty] RunOutcome outcome;
    [ObservableProperty] string title = "";
    [ObservableProperty] string summary = "";
    [ObservableProperty] string elapsed = "";
    [ObservableProperty] string counts = "";
    [ObservableProperty] int problemCount;

    /// <summary>Strip 표의 단계 열: 이 실행에서 쓰는 단계만.</summary>
    [ObservableProperty] IReadOnlyList<StepSetting> steps = Array.Empty<StepSetting>();

    [ObservableProperty] IReadOnlyList<string> lotNames = new[] { All };

    /// <summary>고른 Lot의 Strip, Tray, 문제, 로그만 보인다.</summary>
    [ObservableProperty] string lotFilter = All;

    /// <summary>Unit마다 하나씩 오는 메시지를 로그에서 뺀다.</summary>
    [ObservableProperty] bool hideUnits;

    [ObservableProperty] LotRow? selectedLot;
    [ObservableProperty] StripRow? selectedStrip;
    [ObservableProperty] TrayRow? selectedTray;
    [ObservableProperty] LineProblem? selectedProblem;
    [ObservableProperty] LineLogRow? selectedLog;
    [ObservableProperty] string detailTitle = "";
    [ObservableProperty] string detail = "";

    public JobRunViewModel()
    {
        Strips = View(_strips, row => Shown(row.LotId));
        Trays = View(_trays, row => Shown(row.LotId));
        Problems = View(_problems, row => Shown(row.LotId));
        Log = View(_log, row => Shown(row.Entry.LotId) && !(HideUnits && row.IsUnit));

        static ICollectionView View<T>(ObservableCollection<T> rows, Func<T, bool> show) => new ListCollectionView(rows) { Filter = row => show((T)row) };
    }

    public ObservableCollection<LotRow> Lots { get; } = new();

    public ICollectionView Strips { get; }

    public ICollectionView Trays { get; }

    public ICollectionView Problems { get; }

    public ICollectionView Log { get; }

    /// <summary>지금 진행으로 맞춘다. record가 null이면 Job 없이 주고받은 메시지만 보인다.</summary>
    public void Update(JobRecord? record, IReadOnlyList<LineEntry> log)
    {
        if (record != _record || !ReferenceEquals(log, _source)) Load(record, log);
        for (int i = _log.Count; i < log.Count; i++) _log.Add(new LineLogRow(log[i]));
        if (record != null)
        {
            foreach (var row in Lots) row.Update(record, _equipments);
            foreach (var row in _strips) row.Update(record, Steps);
            foreach (var lot in record.Lots)
                foreach (var tray in lot.Trays.Where(tray => _trays.All(row => row.Tray != tray))) _trays.Add(new TrayRow(lot.LotId, tray));
            foreach (var row in _trays) row.Update();
            for (int i = _problems.Count; i < record.Problems.Count; i++) _problems.Add(record.Problems[i]);
            Outcome = record.Outcome;
            Title = string.Join("  ", new[] { record.Job, record.Line.Name, record.Id, record.Started.ToString("yyyy-MM-dd HH:mm:ss") }.Where(text => text.Length > 0));
            Summary = record.Outcome == RunOutcome.Running ? $"Lot {record.Lots.Count(lot => lot.State == LotState.Done)} / {record.Lots.Count} 끝남" : record.Summary;
            Counts = $"메시지 {log.Count}";
        }
        ProblemCount = _problems.Count;
        ShowDetail();
        Tick();
    }

    /// <summary>실행 시간.</summary>
    public void Tick()
    {
        if (_record is { } record) Elapsed = TimeSpan.FromSeconds(record.Outcome == RunOutcome.Running ? (DateTime.Now - record.Started).TotalSeconds : record.Seconds).ToString(@"h\:mm\:ss");
    }

    void Load(JobRecord? record, IReadOnlyList<LineEntry> log)
    {
        (_record, _source, _subject) = (record, log, null);
        HasRecord = record != null;
        Lots.Clear();
        _strips.Clear();
        _trays.Clear();
        _problems.Clear();
        _log.Clear();
        LotFilter = All;
        LotNames = (record?.Lots.Select(lot => lot.LotId) ?? Enumerable.Empty<string>()).Prepend(All).ToArray();
        Line = record?.Line ?? new();
        Steps = Line.Used.Where(step => step.Scope == StepScope.Strip).ToArray();
        _equipments = Line.Route().Where(name => Steps.Any(step => step.Equipment == name)).ToArray();
        EquipmentHeaders = _equipments.Select(name => $"{name} {Line.Strip}").ToArray();
        (HasStrips, HasTrays, HasUnits) = (Steps.Count > 0, Line.Used.Any(step => step.Scope == StepScope.Tray), Line.Used.Any(step => step.Scope == StepScope.Unit));
        foreach (var lot in record?.Lots ?? new())
        {
            Lots.Add(new LotRow(lot));
            foreach (var strip in lot.Strips) _strips.Add(new StripRow(lot, strip));
        }
    }

    bool Shown(string lotId) => LotFilter == All || lotId == LotFilter;

    partial void OnLotFilterChanged(string value)
    {
        foreach (var view in new[] { Strips, Trays, Problems, Log }) view.Refresh();
    }

    partial void OnHideUnitsChanged(bool value) => Log.Refresh();

    partial void OnSelectedLotChanged(LotRow? value) => Pick(value);

    partial void OnSelectedStripChanged(StripRow? value) => Pick(value);

    partial void OnSelectedTrayChanged(TrayRow? value) => Pick(value);

    partial void OnSelectedProblemChanged(LineProblem? value) => Pick(value);

    partial void OnSelectedLogChanged(LineLogRow? value) => Pick(value);

    // 여러 표에서 고른 줄은 하나만 남긴다: 앞서 골랐던 줄도 다시 누르면 보이게
    void Pick(object? row)
    {
        if (row == null) return;
        if (row is not LotRow) SelectedLot = null;
        if (row is not StripRow) SelectedStrip = null;
        if (row is not TrayRow) SelectedTray = null;
        if (row is not LineProblem) SelectedProblem = null;
        if (row is not LineLogRow) SelectedLog = null;
        _subject = row is LineProblem problem ? _log.FirstOrDefault(log => log.Entry.Time == problem.Time && log.Entry.Problem.Contains(problem.Text)) : row; // 문제를 알아챈 메시지
        ShowDetail();
    }

    void ShowDetail()
    {
        (DetailTitle, Detail) = _subject switch
        {
            LineLogRow row => ($"{row.Entry.Message} {row.Entry.Step}".TrimEnd(), row.Entry.Sml),
            LotRow row => (row.LotId, string.Join("\n", Line.Used.Where(step => step.Scope == StepScope.Lot).Select(step => $"{LotStep(row.Lot, step)}  {step.Equipment}  {step.Title}"))),
            StripRow row => (row.StripId, Maps(Uploads(StepScope.Strip).Select(step => (step.Title, row.Strip.Maps.GetValueOrDefault(step.Id))).Prepend(("처음 Map", _record!.Map)))),
            TrayRow row => (row.TrayId, Maps(Uploads(StepScope.Tray).Take(1).Select(step => (step.Title, row.Tray.Map)))),
            _ => ("본문과 Map", ""),
        };
    }

    // Lot에 한 번 오는 단계의 시각. 폭을 맞춘다 (한글은 두 칸)
    static string LotStep(LotRecord lot, StepSetting step) => lot.Steps.TryGetValue(step.Id, out var time) ? time.ToString("HH:mm:ss") : lot.Missed.Contains(step.Id) ? "빠짐    " : new(' ', 8);

    IEnumerable<StepSetting> Uploads(StepScope scope) => Line.Used.Where(step => step.Message == StepMessage.MapUpload && step.Scope == scope);

    static string Maps(IEnumerable<(string Name, StripMap? Map)> maps)
    {
        var text = new StringBuilder();
        foreach (var (name, map) in maps.Where(m => m.Map is not { RowCount: 0 })) // 처음 Map이 없는 흐름
        {
            var codes = map?.Rows.SelectMany(row => row).Where(code => code != StripMap.Empty).GroupBy(code => code).OrderByDescending(g => g.Count()).Select(g => $"'{g.Key}' {g.Count()}");
            text.Append(name).Append(map == null ? "  아직 없음" : $"  Unit {map.Units} ({string.Join(", ", codes!)})").Append('\n');
            if (map != null) text.Append(map).Append('\n');
            text.Append('\n');
        }
        return text.Length == 0 ? "Map이 없는 흐름" : text.ToString().TrimEnd('\n');
    }
}

/// <summary>Lot 표의 한 줄.</summary>
public sealed partial class LotRow : ObservableObject
{
    readonly LotRecord _lot;

    [ObservableProperty] LotState state;

    /// <summary>장비마다 끝낸 Strip 수.</summary>
    [ObservableProperty] IReadOnlyList<string> cells = Array.Empty<string>();

    /// <summary>처리할 Unit 수. Map이 없어 모르면 비어 있다.</summary>
    [ObservableProperty] string handed = "";

    [ObservableProperty] int ok;
    [ObservableProperty] int ng;
    [ObservableProperty] int total;
    [ObservableProperty] int problems;

    /// <summary>지금 기다리는 것.</summary>
    [ObservableProperty] string waiting = "";

    public LotRow(LotRecord lot) => _lot = lot;

    public LotRecord Lot => _lot;

    public string LotId => _lot.LotId;

    public string MagazineId => _lot.MagazineId;

    public void Update(JobRecord record, IReadOnlyList<string> equipments)
    {
        State = _lot.State;
        var now = equipments.Select(name => $"{record.Finished(_lot, name)} / {_lot.Strips.Count}").ToArray();
        if (!now.SequenceEqual(Cells)) Cells = now;
        Handed = _lot.Handed == 0 ? "" : $"{_lot.Handed}";
        Ok = _lot.Ok;
        Ng = _lot.Ng;
        Total = Ok + Ng;
        Problems = record.Problems.Count(p => p.LotId == LotId);
        Waiting = record.Waiting(_lot);
    }
}

public enum CellState
{
    None,

    Done,

    /// <summary>지금 기다리는 단계.</summary>
    Next,

    /// <summary>뒤 단계가 먼저 왔다.</summary>
    Missed,
}

/// <summary>Strip 표의 한 칸: 단계가 온 시각.</summary>
public sealed record StepCell(string Text, CellState State)
{
    public static StepCell None { get; } = new("", CellState.None);
}

/// <summary>Strip 표의 한 줄.</summary>
public sealed partial class StripRow : ObservableObject
{
    [ObservableProperty] IReadOnlyList<StepCell> cells = Array.Empty<StepCell>();

    // 지금까지 아는 수. 아직 모르면 비어 있다
    [ObservableProperty] string units = "";
    [ObservableProperty] string ok = "";
    [ObservableProperty] string ng = "";

    public StripRow(LotRecord lot, StripRecord strip)
    {
        LotId = lot.LotId;
        Strip = strip;
    }

    public StripRecord Strip { get; }

    public string LotId { get; }

    public string StripId => Strip.StripId;

    public void Update(JobRecord record, IReadOnlyList<StepSetting> steps)
    {
        var next = record.Outcome == RunOutcome.Running ? record.Next(Strip) : null;
        var now = steps.Select(step =>
        {
            bool missed = Strip.Missed.Contains(step.Id);
            return Strip.Steps.TryGetValue(step.Id, out var time) ? new StepCell(time.ToString("HH:mm:ss"), missed ? CellState.Missed : CellState.Done)
                : missed ? new StepCell("빠짐", CellState.Missed)
                : step == next ? new StepCell("대기", CellState.Next)
                : StepCell.None;
        }).ToArray();
        if (!now.SequenceEqual(Cells)) Cells = now;
        bool sorted = Strip.SortedOk + Strip.SortedNg > 0;
        Units = Strip.Handed == 0 ? "" : $"{Strip.Handed}";
        Ok = $"{Strip.Ok ?? (sorted ? Strip.SortedOk : null)}";
        Ng = $"{Strip.Ng ?? (sorted ? Strip.SortedNg : null)}";
    }
}

/// <summary>Tray 표의 한 줄.</summary>
public sealed partial class TrayRow : ObservableObject
{
    [ObservableProperty] int count;
    [ObservableProperty] string ended = "";

    public TrayRow(string lotId, TrayRecord tray)
    {
        LotId = lotId;
        Tray = tray;
    }

    public TrayRecord Tray { get; }

    public string LotId { get; }

    public string TrayId => Tray.TrayId;

    public string Kind => Tray.IsNg ? "NG" : "OK";

    public string Mounted => Tray.Mounted.ToString("HH:mm:ss");

    public void Update()
    {
        Count = Tray.Count;
        Ended = Tray.Ended?.ToString("HH:mm:ss") ?? "";
    }
}

/// <summary>통신 로그 한 줄 (1차 메시지와 회신). 기록에 들어온 뒤에는 바뀌지 않는다.</summary>
public sealed class LineLogRow
{
    public LineLogRow(LineEntry entry) => Entry = entry;

    public LineEntry Entry { get; }

    public string Time => Entry.Time.ToString("HH:mm:ss.fff");

    /// <summary>SEMI 문서처럼 호스트(H)와 장비(E)로 쓴 방향.</summary>
    public string Direction => Entry.Message.Length == 0 ? "" : Entry.FromHost ? "H → E" : "H ← E";

    /// <summary>알아챈 문제와 받은 값.</summary>
    public string Content => Entry.Problem.Length == 0 ? Entry.Data : Entry.Data.Length == 0 ? Entry.Problem : $"{Entry.Problem} ({Entry.Data})";

    public bool IsUnit => Entry.Problem.Length == 0 && Entry.OfUnit;

    public bool IsProblem => Entry.Problem.Length > 0;
}
