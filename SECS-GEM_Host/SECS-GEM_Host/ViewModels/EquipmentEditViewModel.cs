using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem;
using SecsGem.Simulation.Lots;

namespace SECS_GEM_Host.ViewModels;

/// <summary>
/// 장비 하나: 연결과, 장비 사양서에서 옮겨 적는 VID, 리포트(S2F33), 이벤트(S2F35, S2F37).
/// 고른 리포트에 VID를, 고른 이벤트에 리포트를 넣고 뺀다. 번호를 고치면 그 번호를 쓰던 곳도 따라 바뀐다.
/// </summary>
public sealed partial class EquipmentEditViewModel : ObservableObject
{
    readonly LineEditViewModel _line;

    [ObservableProperty] string name;
    [ObservableProperty] HsmsMode mode;
    [ObservableProperty] string ip;
    [ObservableProperty] string port;
    [ObservableProperty] string deviceId;
    [ObservableProperty] string t3;
    [ObservableProperty] SecsFormat idFormat;
    [ObservableProperty] bool onlineRequest;
    [ObservableProperty] bool reportSetup;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveVariableCommand))]
    VariableRowViewModel? selectedVariable;

    /// <summary>VID를 넣고 뺄 리포트.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    [NotifyCanExecuteChangedFor(nameof(RemoveReportCommand))]
    ReportRowViewModel? selectedReport;

    /// <summary>리포트를 연결하고 뺄 이벤트.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEvent))]
    [NotifyCanExecuteChangedFor(nameof(RemoveEventCommand))]
    EventRowViewModel? selectedEvent;

    /// <summary>연결한 뒤 이 장비에 보내는 S2F37, S2F33, S2F35.</summary>
    [ObservableProperty] string preview = "";

    public EquipmentEditViewModel(EquipmentSetting setting, LineEditViewModel line)
    {
        _line = line;
        var link = setting.Link;
        name = setting.Name;
        (mode, ip) = (link.Mode, link.IpAddress);
        port = link.Port.ToString(CultureInfo.InvariantCulture);
        deviceId = link.DeviceId.ToString(CultureInfo.InvariantCulture);
        t3 = link.T3.ToString(CultureInfo.InvariantCulture);
        (idFormat, onlineRequest, reportSetup) = (setting.IdFormat, !setting.NoOnlineRequest, !setting.NoReportSetup);
        foreach (var variable in setting.Variables) Variables.Add(new VariableRowViewModel(variable, this));
        foreach (var report in setting.Reports) Reports.Add(new ReportRowViewModel(report, this));
        foreach (var item in setting.Events) Events.Add(new EventRowViewModel(item, this));
        selectedVariable = Variables.FirstOrDefault();
        selectedReport = Reports.FirstOrDefault();
        selectedEvent = Events.FirstOrDefault();
    }

    public ObservableCollection<VariableRowViewModel> Variables { get; } = new();

    public ObservableCollection<ReportRowViewModel> Reports { get; } = new();

    public ObservableCollection<EventRowViewModel> Events { get; } = new();

    /// <summary>숫자가 아닌 것은 0이 된다 (<see cref="Errors"/>).</summary>
    public EquipmentSetting ToSetting() => new()
    {
        Name = Name.Trim(),
        Link = new LinkSettings
        {
            Mode = Mode,
            IpAddress = Ip.Trim(),
            Port = int.TryParse(Port, out int port) ? port : 0,
            DeviceId = ushort.TryParse(DeviceId, out ushort id) ? id : (ushort)0,
            T3 = double.TryParse(T3, NumberStyles.Float, CultureInfo.InvariantCulture, out double t3) ? t3 : 0,
        },
        IdFormat = IdFormat,
        NoOnlineRequest = !OnlineRequest,
        NoReportSetup = !ReportSetup,
        Variables = Variables.Select(v => new VariableSetting { Vid = Number(v.Vid), Name = v.Name.Trim(), Format = v.Format, Role = v.Role, Value = v.Value.Trim() }).ToList(),
        Reports = Reports.Select(r => new ReportSetting { Rptid = Number(r.Rptid), Name = r.Name.Trim(), Vids = r.Vids.Trim() }).ToList(),
        Events = Events.Select(e => new EventSetting { Ceid = Number(e.Ceid), Name = e.Name.Trim(), Rptids = e.Rptids.Trim(), Off = !e.IsOn }).ToList(),
    };

    /// <summary>저장하면 잃는 글자: 숫자 칸에 든 숫자가 아닌 것.</summary>
    internal IEnumerable<string> Errors() => LinkErrors().Concat(IdErrors());

    /// <summary>연결 설정의 것만.</summary>
    internal IEnumerable<string> LinkErrors()
    {
        if (!int.TryParse(Port, out _)) yield return $"{Name}: Port '{Port}'은(는) 숫자가 아닙니다.";
        if (!ushort.TryParse(DeviceId, out _)) yield return $"{Name}: Device ID '{DeviceId}'은(는) 0~32767의 숫자가 아닙니다.";
        if (!double.TryParse(T3, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) yield return $"{Name}: T3 '{T3}'은(는) 숫자가 아닙니다.";
    }

    IEnumerable<string> IdErrors() => Variables.Select(v => ("VID", v.Vid)).Concat(Reports.Select(r => ("RPTID", r.Rptid))).Concat(Events.Select(e => ("CEID", e.Ceid)))
        .Where(id => !uint.TryParse(id.Item2, out _)).Select(id => $"{Name}: {id.Item1} '{id.Item2}'은(는) 번호가 아닙니다.");

    /// <summary>이벤트에 실리는 값의 이름들, 실리는 순서대로.</summary>
    internal string NamesOf(EventRowViewModel item) =>
        string.Join(", ", Split(item.Rptids).Select(id => Reports.FirstOrDefault(r => r.Id == id)).OfType<ReportRowViewModel>().Select(NamesOf).Where(names => names.Length > 0));

    // ---------- 넣고 빼기 ----------

    /// <summary>장비에서 읽은 것을 넣는다. table은 지금 표(<see cref="ToSetting"/>)의 끝에 줄을 더한 것이다: 더한 줄만 옮긴다.</summary>
    internal void Append(EquipmentSetting table)
    {
        int events = Events.Count;
        foreach (var variable in table.Variables.Skip(Variables.Count)) Variables.Add(new VariableRowViewModel(variable, this));
        foreach (var report in table.Reports.Skip(Reports.Count)) Reports.Add(new ReportRowViewModel(report, this));
        foreach (var item in table.Events.Skip(events)) Events.Add(new EventRowViewModel(item, this));
        IdFormat = table.IdFormat;
        SelectedVariable ??= Variables.FirstOrDefault();
        SelectedEvent = Events.ElementAtOrDefault(events) ?? SelectedEvent;
        _line.Changed();
    }

    /// <summary>고른 리포트에 VID를 넣거나 뺀다.</summary>
    internal void Put(VariableRowViewModel row)
    {
        if (!_line.IsUpdating && SelectedReport is { } report) report.Vids = Toggle(report.Vids, row.Id, row.IsIn);
    }

    /// <summary>고른 이벤트에 리포트를 연결하거나 뺀다.</summary>
    internal void Put(ReportRowViewModel row)
    {
        if (!_line.IsUpdating && SelectedEvent is { } item) item.Rptids = Toggle(item.Rptids, row.Id, row.IsIn);
    }

    /// <summary>VID나 RPTID를 고쳤다: 그 번호를 쓰던 리포트와 이벤트도 새 번호로 바꾼다.</summary>
    internal void Renumber()
    {
        Renumber(Variables, moved => { foreach (var report in Reports) report.Vids = Replace(report.Vids, moved); });
        Renumber(Reports, moved => { foreach (var item in Events) item.Rptids = Replace(item.Rptids, moved); });
    }

    // 숫자가 아니거나 겹치는 번호는 바르게 고칠 때까지 기다린다: 목록에 넣으면 그 번호가 어느 줄이었는지 잃는다
    static void Renumber<T>(IReadOnlyCollection<T> rows, Action<Func<string, string>> replace) where T : NumberedRowViewModel
    {
        var ready = rows.Where(r => r.Id != r.Known && uint.TryParse(r.Id, out _) && rows.Count(x => x.Id == r.Id) == 1).ToList();
        if (ready.Count == 0) return;
        replace(id => rows.Where(r => r.Known == id).ToList() is [var row] && ready.Contains(row) ? row.Id : id);
        foreach (var row in ready) row.Known = row.Id;
    }

    internal void Renamed(EventRowViewModel row, string old) => _line.EventRenamed(row, old);

    // 이벤트를 고르면 그 이벤트의 리포트와 값이 함께 보이게
    partial void OnSelectedEventChanged(EventRowViewModel? value)
    {
        if (value != null && Split(value.Rptids).Select(id => Reports.FirstOrDefault(r => r.Id == id)).FirstOrDefault(r => r != null) is { } first) SelectedReport = first;
    }

    [RelayCommand]
    void AddVariable()
    {
        var row = new VariableRowViewModel(new VariableSetting { Vid = Next(Variables.Select(v => v.Vid)) }, this);
        Insert(Variables, SelectedVariable, row);
        SelectedVariable = row;
    }

    [RelayCommand(CanExecute = nameof(HasVariable))]
    void RemoveVariable()
    {
        string vid = SelectedVariable!.Known;
        SelectedVariable = Remove(Variables, SelectedVariable);
        if (Variables.All(v => v.Known != vid))
            foreach (var report in Reports) report.Vids = Toggle(report.Vids, vid, false);
        Renumber(); // 지운 줄과 겹치던 번호가 있을 수 있다
        _line.Changed();
    }

    [RelayCommand]
    void AddReport()
    {
        var row = new ReportRowViewModel(new ReportSetting { Rptid = Next(Reports.Select(r => r.Rptid)) }, this);
        Insert(Reports, SelectedReport, row);
        SelectedReport = row;
    }

    [RelayCommand(CanExecute = nameof(HasReport))]
    void RemoveReport()
    {
        string rptid = SelectedReport!.Known;
        SelectedReport = Remove(Reports, SelectedReport);
        if (Reports.All(r => r.Known != rptid))
            foreach (var item in Events) item.Rptids = Toggle(item.Rptids, rptid, false);
        Renumber();
        _line.Changed();
    }

    [RelayCommand]
    void AddEvent()
    {
        var row = new EventRowViewModel(new EventSetting { Ceid = Next(Events.Select(e => e.Ceid)) }, this);
        Insert(Events, SelectedEvent, row);
        SelectedEvent = row;
    }

    [RelayCommand(CanExecute = nameof(HasEvent))]
    void RemoveEvent()
    {
        var row = SelectedEvent!;
        SelectedEvent = Remove(Events, row);
        _line.EventRemoved(row);
        _line.Changed();
    }

    bool HasVariable => SelectedVariable != null;

    public bool HasReport => SelectedReport != null;

    public bool HasEvent => SelectedEvent != null;

    // ---------- 화면 맞추기 ----------

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        _line.Changed();
    }

    /// <summary>표의 줄이 바뀌었다.</summary>
    internal void Changed() => _line.Changed();

    /// <summary>고른 리포트와 이벤트에 들어 있는 것을 표시하고, 보낼 메시지를 다시 만든다. LineEditViewModel이 부른다.</summary>
    internal void Refresh()
    {
        var vids = Split(SelectedReport?.Vids ?? "");
        foreach (var row in Variables)
        {
            int at = Array.IndexOf(vids, row.Id);
            (row.IsIn, row.Place) = (at >= 0, at < 0 ? "" : $"{at + 1}");
        }
        var rptids = Split(SelectedEvent?.Rptids ?? "");
        foreach (var row in Reports) (row.IsIn, row.Names) = (rptids.Contains(row.Id), NamesOf(row));
        foreach (var row in Events) row.Names = NamesOf(row);
        Preview = Render();
    }

    string NamesOf(ReportRowViewModel report) => string.Join(", ", Split(report.Vids).Select(id => Variables.FirstOrDefault(v => v.Id == id) is { Name.Length: > 0 } v ? v.Name : $"VID {id}"));

    string Render()
    {
        if (!ReportSetup) return "보내지 않습니다. 위의 표는 장비에 정해져 있는 리포트를 읽는 데 씁니다.";
        if (IdErrors().FirstOrDefault() is { } error) return $"아직 만들 수 없음: {error}";
        try { return string.Join("\n\n", ToSetting().ReportSetup().Select(message => $"{Title(message)}\n{message}")); }
        catch (FormatException ex) { return $"아직 만들 수 없음: {ex.Message}"; }

        static string Title(SecsMessage message) => (message.Function, message.Item![1].Count) switch
        {
            (37, 0) => "이벤트 모두 끄기",
            (33, 0) => "리포트 모두 지우기",
            (33, _) => "리포트 정의",
            (35, _) => "이벤트에 리포트 연결",
            _ => "이벤트 켜기",
        };
    }

    // ---------- 도우미 ----------

    static string[] Split(string list) => list.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);

    static string Toggle(string list, string id, bool on) => string.Join(", ", Split(list).Where(x => x != id).Concat(on ? new[] { id } : Array.Empty<string>()));

    // 바뀌는 번호가 없으면 적은 그대로 둔다
    static string Replace(string list, Func<string, string> moved) => Split(list) is var ids && ids.Any(id => moved(id) != id) ? string.Join(", ", ids.Select(moved)) : list;

    static uint Number(string text) => uint.TryParse(text, out uint id) ? id : 0;

    static uint Next(IEnumerable<string> numbers) => numbers.Select(Number).DefaultIfEmpty(0u).Max() is < uint.MaxValue and var last ? last + 1 : 1;

    static void Insert<T>(ObservableCollection<T> rows, T? after, T row) => rows.Insert(after == null ? rows.Count : rows.IndexOf(after) + 1, row);

    /// <summary>줄을 지우고, 다음에 고를 줄을 돌려준다.</summary>
    internal static T? Remove<T>(ObservableCollection<T> rows, T row) where T : class
    {
        int i = rows.IndexOf(row);
        rows.RemoveAt(i);
        return rows.ElementAtOrDefault(Math.Min(i, rows.Count - 1));
    }
}

/// <summary>번호로 가리키는 줄: VID와 리포트.</summary>
public abstract class NumberedRowViewModel : ObservableObject
{
    /// <summary>번호 칸의 글자.</summary>
    internal abstract string Id { get; }

    /// <summary>이 줄을 가리키는 목록에 지금 적혀 있는 번호. 번호를 잘못 적은 동안에는 <see cref="Id"/>와 다르다.</summary>
    internal string Known { get; set; } = "";
}

/// <summary>VID 표의 한 줄.</summary>
public sealed partial class VariableRowViewModel : NumberedRowViewModel
{
    readonly EquipmentEditViewModel _equipment;

    [ObservableProperty] string vid;
    [ObservableProperty] string name;
    [ObservableProperty] SecsFormat format;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValue))]
    ValueRole role;

    [ObservableProperty] string value;

    /// <summary>고른 리포트에 실린다.</summary>
    [ObservableProperty] bool isIn;

    /// <summary>고른 리포트에서 몇 번째인지.</summary>
    [ObservableProperty] string place = "";

    public VariableRowViewModel(VariableSetting setting, EquipmentEditViewModel equipment)
    {
        _equipment = equipment;
        Known = vid = setting.Vid.ToString(CultureInfo.InvariantCulture);
        (name, format, role, value) = (setting.Name, setting.Format, setting.Role, setting.Value);
    }

    internal override string Id => Vid.Trim();

    /// <summary>값을 적는 줄인가: 쓰임이 없는 값, 그리고 양품과 불량을 나타내는 값. 나머지는 가상 장비가 Lot에 맞춰 채운다.</summary>
    public bool HasValue => Role is ValueRole.None or ValueRole.Result or ValueRole.TrayType;

    partial void OnVidChanged(string value) => _equipment.Renumber();

    partial void OnIsInChanged(bool value) => _equipment.Put(this);

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        _equipment.Changed();
    }
}

/// <summary>리포트 표의 한 줄.</summary>
public sealed partial class ReportRowViewModel : NumberedRowViewModel
{
    readonly EquipmentEditViewModel _equipment;

    [ObservableProperty] string rptid;
    [ObservableProperty] string name;

    /// <summary>실리는 순서대로. 예: 3002, 3003</summary>
    [ObservableProperty] string vids;

    /// <summary>고른 이벤트에 연결되어 있다.</summary>
    [ObservableProperty] bool isIn;

    /// <summary>실리는 값의 이름들.</summary>
    [ObservableProperty] string names = "";

    public ReportRowViewModel(ReportSetting setting, EquipmentEditViewModel equipment)
    {
        _equipment = equipment;
        Known = rptid = setting.Rptid.ToString(CultureInfo.InvariantCulture);
        (name, vids) = (setting.Name, setting.Vids);
    }

    internal override string Id => Rptid.Trim();

    partial void OnRptidChanged(string value) => _equipment.Renumber();

    partial void OnIsInChanged(bool value) => _equipment.Put(this);

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        _equipment.Changed();
    }
}

/// <summary>이벤트 표의 한 줄. 단계가 이 줄을 가리킨다.</summary>
public sealed partial class EventRowViewModel : ObservableObject
{
    readonly EquipmentEditViewModel _equipment;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text))]
    string ceid;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text))]
    string name;

    /// <summary>연결한 RPTID. 예: 3, 5</summary>
    [ObservableProperty] string rptids;

    /// <summary>S2F37로 켠다.</summary>
    [ObservableProperty] bool isOn;

    /// <summary>실리는 값의 이름들.</summary>
    [ObservableProperty] string names = "";

    public EventRowViewModel(EventSetting setting, EquipmentEditViewModel equipment)
    {
        _equipment = equipment;
        ceid = setting.Ceid.ToString(CultureInfo.InvariantCulture);
        (name, rptids, isOn) = (setting.Name, setting.Rptids, !setting.Off);
    }

    /// <summary>단계 표에서 고를 때의 글자.</summary>
    public string Text => $"{Ceid} {Name}";

    partial void OnNameChanged(string? oldValue, string newValue) => _equipment.Renamed(this, oldValue!);

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        _equipment.Changed();
    }
}
