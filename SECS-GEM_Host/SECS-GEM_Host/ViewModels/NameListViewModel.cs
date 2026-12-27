using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem.Simulation.Lots;

namespace SECS_GEM_Host.ViewModels;

/// <summary>[장비에서 읽기] 창: 장비가 알려 준 VID와 이벤트 가운데 표에 넣을 것을 고른다. 이벤트를 고르면 딸린 VID도 함께 고른다.</summary>
public sealed partial class NameListViewModel : ObservableObject
{
    readonly LineHost _host;
    readonly string _name; // 이 연결에서 장비를 부르는 이름
    readonly EquipmentSetting _table;
    readonly CancellationTokenSource _closed = new();
    NameList _names = new();
    List<NameRow> _variables = new(), _events = new();

    /// <summary>번호나 이름으로 거른다.</summary>
    [ObservableProperty] string search = "";

    /// <summary>고른 이벤트의 VID로 리포트를 만들어 연결한다.</summary>
    [ObservableProperty] bool withReports = true;

    /// <summary>목록이 오기 전까지: 연결이 어디까지 되었는지.</summary>
    [ObservableProperty] string status = "";

    [ObservableProperty] ICollectionView? variables;
    [ObservableProperty] ICollectionView? events;
    [ObservableProperty] string variableCount = "";
    [ObservableProperty] string eventCount = "";

    /// <summary>받지 못한 목록과 그 까닭.</summary>
    [ObservableProperty] string problems = "";

    /// <summary>[넣기]로 더해지는 수.</summary>
    [ObservableProperty] string counts = "";

    /// <param name="host">물어볼 연결.</param>
    /// <param name="name">그 연결에서 장비를 부르는 이름.</param>
    /// <param name="table">장비의 지금 표. 고치지 않는다.</param>
    public NameListViewModel(LineHost host, string name, EquipmentSetting table) => (_host, _name, _table) = (host, name, table);

    /// <summary>[넣기]를 끝냈다: 창을 닫고 <see cref="AddTo"/>로 넣는다.</summary>
    public event Action? Done;

    public string Title => $"{_table.Name}에서 읽기";

    /// <summary>연결되기를 기다려서 목록을 읽는다. <see cref="Stop"/>하면 그만둔다.</summary>
    public async Task ReadAsync()
    {
        try
        {
            while (!_host.IsOnline(_name))
            {
                Status = $"{_table.Link.IpAddress}:{_table.Link.Port}  {_host.Status(_name)}";
                await Task.Delay(100, _closed.Token);
            }
            Status = "목록을 읽는 중";
            _names = await _host.ReadNamesAsync(_name, _closed.Token);
        }
        catch (OperationCanceledException) { return; }
        var known = _table.Variables.Select(v => v.Vid).ToHashSet();
        _variables = _names.Variables.Select(v => new NameRow(v, known.Contains(v.Vid), _ => Count())).ToList();
        _events = _names.Events.Select(e => new NameRow(e, _table.Event(e.Ceid) != null, Follow)).ToList();
        Variables = new ListCollectionView(_variables) { Filter = IsShown };
        Events = new ListCollectionView(_events) { Filter = IsShown };
        VariableCount = $"S1F12 {_variables.Count(v => v.Kind == "SV")}개, S1F22 {_variables.Count(v => v.Kind == "DV")}개";
        EventCount = $"S1F24 {_events.Count}개";
        Problems = string.Join("\n", _names.Problems);
        Status = "";
        Count();
    }

    public void Stop() => _closed.Cancel();

    /// <summary>고른 것을 표 끝에 더하고, 무엇을 넣었는지 글로 돌려준다.</summary>
    public string AddTo(EquipmentSetting table)
    {
        var (had, format) = (table.Variables.Count, table.IdFormat);
        var lines = new List<string> { $"{table.Name} 표 끝에 {Put(table)}를 넣었습니다." };
        if (table.IdFormat != format) lines.Add($"ID 형식을 장비에 맞췄습니다: {table.IdFormat}");
        var unknown = table.Variables.Skip(had).Where(v => !_names.Formats.ContainsKey(v.Vid)).Select(v => v.Vid).ToList();
        if (unknown.Count > 0) lines.Add($"형식을 알 수 없어서 A로 넣은 VID: {string.Join(", ", unknown.Take(20))}" + (unknown.Count > 20 ? $" 외 {unknown.Count - 20}개" : ""));
        return string.Join("\n", lines.Concat(_names.Problems));
    }

    string Put(EquipmentSetting table)
    {
        static HashSet<uint> Chosen(IEnumerable<NameRow> rows) => rows.Where(row => row.IsChosen).Select(row => row.Id).ToHashSet();
        var (variables, events, reports) = (table.Variables.Count, table.Events.Count, table.Reports.Count);
        _names.AddTo(table, Chosen(_variables), Chosen(_events), WithReports);
        return $"VID {table.Variables.Count - variables}개, 이벤트 {table.Events.Count - events}개, 리포트 {table.Reports.Count - reports}개";
    }

    // 이벤트를 고르면 딸린 VID도 고르고, 빼면 고른 다른 이벤트에 없는 것만 뺀다
    void Follow(NameRow item)
    {
        var needed = _events.Where(e => e.IsChosen && !e.IsKnown).SelectMany(e => e.Vids).ToHashSet();
        foreach (var row in _variables.Where(v => !v.IsKnown && item.Vids.Contains(v.Id))) row.IsChosen = needed.Contains(row.Id);
        Count();
    }

    void Count()
    {
        Counts = Put(new EquipmentSetting { Variables = new(_table.Variables), Reports = new(_table.Reports), Events = new(_table.Events) });
        AddCommand.NotifyCanExecuteChanged();
    }

    bool IsShown(object row) => $"{((NameRow)row).Id} {((NameRow)row).Name}".Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase);

    partial void OnSearchChanged(string value)
    {
        Variables?.Refresh();
        Events?.Refresh();
    }

    partial void OnWithReportsChanged(bool value) => Count();

    bool HasChosen() => _variables.Concat(_events).Any(row => row.IsChosen && !row.IsKnown);

    /// <summary>[넣기]: 목록에는 형식이 없어서, 고른 SV의 지금 값을 물어 형식을 알아낸 뒤에 넣는다.</summary>
    [RelayCommand(CanExecute = nameof(HasChosen))]
    async Task Add()
    {
        Counts = "고른 VID의 형식을 읽는 중";
        var svids = _variables.Where(v => v.IsChosen && !v.IsKnown && v.Kind == "SV").Select(v => v.Id).ToList();
        try { await _host.ReadFormatsAsync(_name, _names, svids, _closed.Token); }
        catch (OperationCanceledException) { return; }
        Done?.Invoke();
    }
}

/// <summary>장비가 알려 준 VID나 이벤트 한 줄.</summary>
public sealed partial class NameRow : ObservableObject
{
    readonly Action<NameRow> _changed;

    [ObservableProperty] bool isChosen;

    public NameRow(NamedVariable variable, bool isKnown, Action<NameRow> changed) : this(variable.Vid, variable.Name, isKnown, changed) => (Units, Kind) = (variable.Units, variable.Kind);

    public NameRow(NamedEvent item, bool isKnown, Action<NameRow> changed) : this(item.Ceid, item.Name, isKnown, changed) => Vids = item.Vids;

    NameRow(uint id, string name, bool isKnown, Action<NameRow> changed)
    {
        (Id, Name, IsKnown, isChosen) = (id, isKnown ? $"{name} (표에 있음)".Trim() : name, isKnown, isKnown);
        _changed = changed;
    }

    public uint Id { get; }

    public string Name { get; }

    /// <summary>표에 이미 있어서 고를 수 없다.</summary>
    public bool IsKnown { get; }

    public string Units { get; } = "";

    /// <summary>SV, DV. 이벤트에만 적혀 있던 VID면 비어 있다.</summary>
    public string Kind { get; } = "";

    /// <summary>이벤트에 딸린 VID.</summary>
    public IReadOnlyList<uint> Vids { get; } = Array.Empty<uint>();

    public string VidList => string.Join(", ", Vids);

    partial void OnIsChosenChanged(bool value) => _changed(this);
}
