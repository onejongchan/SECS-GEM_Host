using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem;
using SecsGem.Simulation.Lots;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>콤보 상자 항목. 글자가 구성에서 부르는 이름(Strip, Wafer 등)을 따라 바뀐다.</summary>
public sealed partial class NounOption<T> : ObservableObject
{
    [ObservableProperty] string text = "";

    public NounOption(T value) => Value = value;

    public T Value { get; }
}

/// <summary>
/// 장비 구성 하나의 편집 사본: 장비들과, Lot이 지나가는 단계들.
/// 단계는 장비와 이벤트의 줄을 직접 가리킨다. 그래서 장비 이름이나 CEID를 고치면 단계도 따라 바뀐다.
/// </summary>
public sealed partial class LineEditViewModel : ObservableObject
{
    readonly IDialogs _dialogs;
    string _saved;

    [ObservableProperty] string name;

    /// <summary>Lot을 담아 오는 것, 한 장씩 다루는 것, Unit을 나눠 담는 것의 이름.</summary>
    [ObservableProperty] string magazine;
    [ObservableProperty] string strip;
    [ObservableProperty] string tray;

    [ObservableProperty] string goodCodes;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyEquipmentCommand), nameof(RemoveEquipmentCommand))]
    EquipmentEditViewModel? selectedEquipment;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveStepCommand), nameof(ShowEventCommand))]
    StepRowViewModel? selectedStep;

    /// <summary>0: 리포트와 이벤트, 1: 단계.</summary>
    [ObservableProperty] int tab;

    [ObservableProperty] bool isDirty;

    /// <summary>연결하기 전에 고칠 것. 저장은 할 수 있다.</summary>
    [ObservableProperty] IReadOnlyList<string> problems = Array.Empty<string>();

    public LineEditViewModel(LineProfile line, IDialogs dialogs)
    {
        _dialogs = dialogs;
        (name, magazine, strip, tray, goodCodes) = (line.Name, line.Magazine, line.Strip, line.Tray, line.GoodCodes);
        foreach (var equipment in line.Equipments) Equipments.Add(new EquipmentEditViewModel(equipment, this));
        foreach (var step in line.Steps) Steps.Add(new StepRowViewModel(step, this));
        selectedEquipment = Equipments.FirstOrDefault();
        selectedStep = Steps.FirstOrDefault();
        _saved = ScenarioJson.Serialize(ToLine());
        Changed();
    }

    public ObservableCollection<EquipmentEditViewModel> Equipments { get; } = new();

    public ObservableCollection<StepRowViewModel> Steps { get; } = new();

    // 화면이 구성을 하나씩만 고치므로 목록도 하나만 둔다: 구성마다 두면 콤보 상자가 목록을 바꾸면서 고른 값을 비운다

    public static IReadOnlyList<NounOption<ValueRole>> Roles { get; } = Enum.GetValues<ValueRole>().Select(role => new NounOption<ValueRole>(role)).ToArray();

    public static IReadOnlyList<NounOption<StepScope>> Scopes { get; } = Enum.GetValues<StepScope>().Select(scope => new NounOption<StepScope>(scope)).ToArray();

    /// <summary>다시 계산하는 중: 이때 바뀌는 표시는 사용자가 고친 것이 아니다.</summary>
    internal bool IsUpdating { get; private set; }

    public LineProfile ToLine() => new()
    {
        Name = Name.Trim(),
        Magazine = Magazine.Trim(),
        Strip = Strip.Trim(),
        Tray = Tray.Trim(),
        GoodCodes = GoodCodes.Trim(),
        Equipments = Equipments.Select(e => e.ToSetting()).ToList(),
        Steps = Steps.Select(s => s.ToSetting()).ToList(),
    };

    /// <summary>저장할 수 없는 까닭: 단계가 가리키는 장비를 다시 찾을 수 없게 되거나, 번호 칸에 쓴 글자를 잃는다. 없으면 null.</summary>
    public string? Check()
    {
        if (Name.Trim().Length == 0) return "장비 구성의 이름을 넣으세요.";
        if (Equipments.Any(e => e.Name.Trim().Length == 0)) return "이름이 빈 장비가 있습니다.";
        if (Equipments.GroupBy(e => e.Name.Trim()).FirstOrDefault(g => g.Count() > 1) is { } same) return $"이름이 같은 장비가 여러 개입니다: {same.Key}";
        return Errors().FirstOrDefault();
    }

    IEnumerable<string> Errors() => Equipments.SelectMany(e => e.Errors()).Concat(Steps.Select((step, i) => step.Error is { } error ? $"{i + 1}. {step.Title}: {error}" : null).OfType<string>());

    /// <summary>지금 내용이 저장되었다.</summary>
    public void Saved()
    {
        _saved = ScenarioJson.Serialize(ToLine());
        Changed();
    }

    // ---------- 장비 ----------

    [RelayCommand]
    void AddEquipment() => Add(new EquipmentSetting { Name = "EQP" });

    /// <summary>[복사]: 비슷한 장비를 더할 때 VID, 리포트, 이벤트를 다시 적지 않게. 단계는 복사하지 않는다.</summary>
    [RelayCommand(CanExecute = nameof(HasEquipment))]
    void CopyEquipment() => Add(SelectedEquipment!.ToSetting());

    void Add(EquipmentSetting setting)
    {
        string unique = setting.Name;
        for (int i = 2; Equipments.Any(e => e.Name.Trim() == unique); i++) unique = $"{setting.Name}-{i}";
        setting.Name = unique;
        if (Equipments.Count > 0) setting.Link.Port = Math.Min(Equipments.Max(e => e.ToSetting().Link.Port) + 1, 65535);
        var added = new EquipmentEditViewModel(setting, this);
        Equipments.Add(added);
        SelectedEquipment = added;
    }

    [RelayCommand(CanExecute = nameof(HasEquipment))]
    void RemoveEquipment()
    {
        var removed = SelectedEquipment!;
        var steps = Steps.Where(s => s.Equipment == removed).ToList();
        if (!_dialogs.Confirm($"{removed.Name}: 이 장비의 연결, VID, 리포트, 이벤트" + (steps.Count > 0 ? $"와 단계 {steps.Count}개를 지울까요?" : "를 지울까요?"))) return;
        foreach (var step in steps) Steps.Remove(step);
        SelectedEquipment = EquipmentEditViewModel.Remove(Equipments, removed);
        Changed();
    }

    bool HasEquipment() => SelectedEquipment != null;

    // ---------- 단계 ----------

    /// <summary>[추가]: 고른 단계 아래에 같은 장비의 다음 이벤트로.</summary>
    [RelayCommand]
    void AddStep()
    {
        var equipment = SelectedStep?.Equipment ?? SelectedEquipment;
        int at = SelectedStep == null ? Steps.Count : Steps.IndexOf(SelectedStep) + 1;
        int id = 1;
        while (Steps.Any(s => s.Id == $"Step{id}")) id++;
        // 아직 단계가 없는 이벤트: 고른 단계의 이벤트 다음 것부터
        var events = equipment?.Events.ToList() ?? new();
        int from = SelectedStep?.Event is { } last ? events.IndexOf(last) + 1 : 0;
        var next = events.Skip(from).Concat(events.Take(from)).FirstOrDefault(e => Steps.All(s => s.Event != e || !s.IsEvent));
        var added = new StepRowViewModel(new StepSetting { Id = $"Step{id}", Title = next?.Name ?? "", Scope = SelectedStep?.Scope ?? StepScope.Lot }, this, equipment, next);
        Steps.Insert(at, added);
        SelectedStep = added;
    }

    [RelayCommand(CanExecute = nameof(HasStep))]
    void RemoveStep()
    {
        SelectedStep = EquipmentEditViewModel.Remove(Steps, SelectedStep!);
        Changed();
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    void MoveUp() => Move(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    void MoveDown() => Move(1);

    void Move(int by)
    {
        var moved = SelectedStep!;
        int at = Steps.IndexOf(moved);
        Steps.Move(at, at + by);
        SelectedStep = moved;
        Changed();
    }

    bool HasStep() => SelectedStep != null;

    bool CanMoveUp() => SelectedStep != null && Steps.IndexOf(SelectedStep) > 0;

    bool CanMoveDown() => SelectedStep != null && Steps.IndexOf(SelectedStep) < Steps.Count - 1;

    /// <summary>[이벤트 보기]: 고른 단계의 이벤트를 리포트와 이벤트 표에서 고른다.</summary>
    [RelayCommand(CanExecute = nameof(HasStep))]
    void ShowEvent()
    {
        if (SelectedStep is not { Equipment: { } equipment } step) return;
        SelectedEquipment = equipment;
        if (step is { IsEvent: true, Event: { } item }) equipment.SelectedEvent = item;
        Tab = 0;
    }

    /// <summary>이벤트를 표에서 지웠다.</summary>
    internal void EventRemoved(EventRowViewModel item)
    {
        foreach (var step in Steps.Where(s => s.Event == item)) step.ClearEvent();
    }

    /// <summary>이벤트 이름을 고쳤다: 이름을 따로 정하지 않은 단계는 따라 바꾼다.</summary>
    internal void EventRenamed(EventRowViewModel item, string old)
    {
        foreach (var step in Steps.Where(s => s.Event == item && s.Title == old)) step.Title = item.Name;
    }

    // ---------- 화면 맞추기 ----------

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        Changed();
    }

    /// <summary>무엇이든 바뀌었다: 표의 표시, 보낼 메시지, 고칠 것, 저장할 것이 있는지를 다시 계산한다.</summary>
    internal void Changed()
    {
        if (IsUpdating) return;
        IsUpdating = true;
        try
        {
            foreach (var role in Roles) role.Text = RoleText(role.Value);
            foreach (var scope in Scopes) scope.Text = NounOf(scope.Value);
            foreach (var equipment in Equipments) equipment.Refresh();
            var line = ToLine();
            Problems = Errors().ToList() is { Count: > 0 } errors ? errors : line.Problems();
            for (int i = 0; i < Steps.Count; i++) Steps[i].Refresh(i + 1, Problems);
            IsDirty = ScenarioJson.Serialize(line) != _saved;
        }
        finally { IsUpdating = false; }
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
    }

    string NounOf(StepScope scope) => scope switch
    {
        StepScope.Lot => "Lot",
        StepScope.Strip => Strip,
        StepScope.Unit => "Unit",
        _ => Tray,
    };

    string RoleText(ValueRole role) => role switch
    {
        ValueRole.LotId => "Lot ID",
        ValueRole.MagazineId => $"{Magazine} ID",
        ValueRole.StripId => $"{Strip} ID",
        ValueRole.UnitNo => "Unit 번호",
        ValueRole.Result => "판정",
        ValueRole.TrayId => $"{Tray} ID",
        ValueRole.TrayType => $"{Tray} 구분",
        ValueRole.PocketNo => $"{Tray} 포켓 번호",
        ValueRole.UnitCount => "Unit 수",
        ValueRole.OkCount => "양품 수",
        ValueRole.NgCount => "불량 수",
        _ => "",
    };
}

/// <summary>단계 표의 한 줄.</summary>
public sealed partial class StepRowViewModel : ObservableObject
{
    readonly LineEditViewModel _line;
    EquipmentEditViewModel? _equipment;
    EventRowViewModel? _event;

    [ObservableProperty] bool isUsed;
    [ObservableProperty] string title;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEvent), nameof(IsCommand))]
    StepMessage message;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ParameterValues))]
    StepScope scope;

    [ObservableProperty] string rcmd;
    [ObservableProperty] string seconds;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveParameterCommand))]
    ParameterRowViewModel? selectedParameter;

    [ObservableProperty] int number;

    /// <summary>이벤트에 실리는 값이나 명령의 파라미터, 순서대로.</summary>
    [ObservableProperty] string values = "";

    /// <summary>이 단계에서 고칠 것.</summary>
    [ObservableProperty] string problem = "";

    /// <summary>명령이면, 보낼 메시지의 예.</summary>
    [ObservableProperty] string sample = "";

    /// <param name="setting">단계.</param>
    /// <param name="line">이 단계가 든 구성. 장비들을 먼저 채워 둔다.</param>
    /// <param name="equipment">새 단계의 장비. 없으면 setting의 이름으로 찾는다.</param>
    /// <param name="item">새 단계의 이벤트. 없으면 setting의 CEID로 찾는다.</param>
    public StepRowViewModel(StepSetting setting, LineEditViewModel line, EquipmentEditViewModel? equipment = null, EventRowViewModel? item = null)
    {
        _line = line;
        Id = setting.Id;
        (isUsed, title, message, scope, rcmd) = (!setting.Off, setting.Title, setting.Message, setting.Scope, setting.Rcmd);
        seconds = setting.Seconds.ToString(CultureInfo.InvariantCulture);
        _equipment = equipment ?? line.Equipments.FirstOrDefault(e => e.Name == setting.Equipment);
        _event = item ?? _equipment?.Events.FirstOrDefault(e => e.Ceid == setting.Ceid.ToString(CultureInfo.InvariantCulture));
        foreach (var parameter in setting.Parameters) Parameters.Add(new ParameterRowViewModel(parameter, this));
        selectedParameter = Parameters.FirstOrDefault();
    }

    public string Id { get; }

    // 두 콤보 상자는 목록이 바뀌는 동안 잠시 null을 보낸다: 무시한다

    public EquipmentEditViewModel? Equipment
    {
        get => _equipment;
        set
        {
            if (value == null || value == _equipment) return;
            (_equipment, _event) = (value, value.Events.FirstOrDefault(e => e.Ceid == _event?.Ceid));
            OnPropertyChanged(nameof(Equipment));
            OnPropertyChanged(nameof(Event));
        }
    }

    /// <summary>S6F11 단계의 이벤트.</summary>
    public EventRowViewModel? Event
    {
        get => _event;
        set
        {
            if (value == null || value == _event) return;
            bool follow = Title.Length == 0 || Title == _event?.Name; // 이름을 따로 정하지 않았으면 이벤트 이름을 쓴다
            _event = value;
            if (follow) Title = value.Name;
            OnPropertyChanged(nameof(Event));
        }
    }

    public ObservableCollection<ParameterRowViewModel> Parameters { get; } = new();

    public bool IsEvent => Message == StepMessage.Event;

    public bool IsCommand => Message == StepMessage.Command;

    /// <summary>파라미터 값에 넣을 수 있는 {이름}.</summary>
    public IReadOnlyList<string> ParameterValues => LotCommand.Names(Scope).Select(name => $"{{{name}}}").ToArray();

    /// <summary>저장하면 잃는 글자.</summary>
    internal string? Error => TryRead(out _) ? null : $"시간 '{Seconds}'은(는) 숫자가 아닙니다.";

    public StepSetting ToSetting() => new()
    {
        Id = Id,
        Equipment = Equipment?.Name.Trim() ?? "",
        Title = Title.Trim(),
        Message = Message,
        Scope = Scope,
        Off = !IsUsed,
        Ceid = IsEvent && uint.TryParse(Event?.Ceid, out uint ceid) ? ceid : 0,
        Rcmd = IsCommand ? Rcmd.Trim() : "",
        Parameters = IsCommand ? Parameters.Select(p => new PresetItem { Name = p.Name.Trim(), Format = p.Format, Value = p.Value.Trim() }).ToList() : new(),
        Seconds = TryRead(out double seconds) ? seconds : 0,
    };

    bool TryRead(out double seconds) => double.TryParse(Seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) && seconds is >= 0 and <= 86400;

    internal void ClearEvent()
    {
        _event = null;
        OnPropertyChanged(nameof(Event));
    }

    [RelayCommand]
    void AddParameter()
    {
        // 아직 쓰지 않은 {이름}의 다음 것
        string value = ParameterValues.FirstOrDefault(v => Parameters.All(p => p.Value != v)) ?? "";
        var added = new ParameterRowViewModel(new PresetItem { Name = value.Trim('{', '}'), Format = SecsFormat.A, Value = value }, this);
        Parameters.Insert(SelectedParameter == null ? Parameters.Count : Parameters.IndexOf(SelectedParameter) + 1, added);
        SelectedParameter = added;
    }

    [RelayCommand(CanExecute = nameof(HasParameter))]
    void RemoveParameter()
    {
        SelectedParameter = EquipmentEditViewModel.Remove(Parameters, SelectedParameter!);
        _line.Changed();
    }

    bool HasParameter() => SelectedParameter != null;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        _line.Changed();
    }

    /// <summary>파라미터 표의 줄이 바뀌었다.</summary>
    internal void Changed() => _line.Changed();

    internal void Refresh(int number, IReadOnlyList<string> problems)
    {
        Number = number;
        string prefix = $"{number}. ";
        Problem = string.Join("\n", problems.Where(p => p.StartsWith(prefix, StringComparison.Ordinal)).Select(p => p[prefix.Length..]));
        Values = IsEvent ? Event == null ? "" : Equipment!.NamesOf(Event) : IsCommand ? string.Join(", ", Parameters.Select(p => p.Name)) : "";
        Sample = IsCommand ? Render() : "";
    }

    string Render()
    {
        var strips = new[] { "STRIP-001", "STRIP-002" }.Select(id => new StripRecord { StripId = id }).ToList();
        var lot = new LotRecord { LotId = "LOT-001", MagazineId = "MAG-001", Strips = strips };
        StepRecord target = Scope switch
        {
            StepScope.Strip => strips[0],
            StepScope.Tray => new TrayRecord { TrayId = "TRAY-001" },
            _ => lot,
        };
        try { return new LotCommand(ToSetting(), lot, target).Build("RECIPE-01").ToString(); }
        catch (FormatException ex) { return $"아직 만들 수 없음: {ex.Message}"; }
    }
}

/// <summary>명령 파라미터 표의 한 줄.</summary>
public sealed partial class ParameterRowViewModel : ObservableObject
{
    readonly StepRowViewModel _step;

    [ObservableProperty] string name;
    [ObservableProperty] SecsFormat format;
    [ObservableProperty] string value;

    public ParameterRowViewModel(PresetItem item, StepRowViewModel step)
    {
        _step = step;
        (name, format, value) = (item.Name, item.Format, item.Value);
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        _step.Changed();
    }
}
