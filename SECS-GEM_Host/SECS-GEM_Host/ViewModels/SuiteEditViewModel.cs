using System.Collections;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>연속 실행 하나의 편집 사본: 시나리오의 순서와, 줄마다 다르게 쓸 처음 값.</summary>
public sealed partial class SuiteEditViewModel : ObservableObject
{
    readonly ProjectStore _store;
    string _saved;

    [ObservableProperty] string name;
    [ObservableProperty] string description;
    [ObservableProperty] string repeat;
    [ObservableProperty] string interval;
    [ObservableProperty] bool stopOnFailure;
    [ObservableProperty] bool isDirty;

    /// <summary>넣을 수 있는 시나리오.</summary>
    [ObservableProperty] IReadOnlyList<string> scenarioNames = Array.Empty<string>();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand), nameof(CopyCommand), nameof(MoveUpCommand), nameof(MoveDownCommand))]
    SuiteItemViewModel? selected;

    public SuiteEditViewModel(Suite suite, ProjectStore store)
    {
        _store = store;
        (name, description, stopOnFailure) = (suite.Name, suite.Description, suite.StopOnFailure);
        (repeat, interval) = (suite.Repeat.ToString(), suite.Interval.ToString(CultureInfo.InvariantCulture));
        foreach (var item in suite.Items) Items.Add(new SuiteItemViewModel(item, store, Changed));
        ReadScenarios();
        Number();
        selected = Items.FirstOrDefault();
        _saved = ScenarioJson.Serialize(ToSuite());
    }

    public ObservableCollection<SuiteItemViewModel> Items { get; } = new();

    public Suite ToSuite() => new()
    {
        Name = Name.Trim(),
        Description = Description.Trim(),
        Repeat = int.TryParse(Repeat, out int times) ? times : 0,
        Interval = double.TryParse(Interval, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) ? seconds : -1,
        StopOnFailure = StopOnFailure,
        Items = Items.Select(item => item.ToItem()).ToList(),
    };

    /// <summary>저장할 수 없는 까닭. 없으면 null.</summary>
    public string? Error() => ToSuite() switch
    {
        { Repeat: < 1 or > 1000 } => "반복은 1~1000번입니다.",
        { Interval: < 0 or > 3600 } => "시나리오 사이에 쉬는 시간은 0~3600초입니다.",
        _ => null,
    };

    /// <summary>지금 내용이 저장되었다.</summary>
    public void Saved()
    {
        _saved = ScenarioJson.Serialize(ToSuite());
        IsDirty = false;
    }

    /// <summary>시나리오가 저장되거나 지워졌다: 목록과 변수를 다시 읽는다.</summary>
    public void ReadScenarios()
    {
        ScenarioNames = _store.Scenarios.Select(s => s.Name).ToArray();
        foreach (var item in Items) item.ReadVariables();
    }

    /// <summary>시나리오의 이름이 바뀌었다. 저장된 것은 이미 새 이름이다.</summary>
    public void ScenarioRenamed(string old, string name)
    {
        var saved = ScenarioJson.Deserialize<Suite>(_saved);
        foreach (var item in saved.Items.Where(item => item.Scenario == old)) item.Scenario = name;
        _saved = ScenarioJson.Serialize(saved);
        foreach (var item in Items.Where(item => item.Scenario == old)) item.Scenario = name;
        Changed();
    }

    partial void OnNameChanged(string value) => Changed();

    partial void OnDescriptionChanged(string value) => Changed();

    partial void OnRepeatChanged(string value) => Changed();

    partial void OnIntervalChanged(string value) => Changed();

    partial void OnStopOnFailureChanged(bool value) => Changed();

    /// <summary>[넣기]: 오른쪽 목록에서 고른 시나리오들을 고른 줄 아래에. 고른 줄이 없으면 끝에.</summary>
    [RelayCommand]
    void Add(IList? names)
    {
        var chosen = names?.Cast<string>().ToHashSet() ?? new();
        foreach (var scenario in ScenarioNames.Where(chosen.Contains)) Insert(new SuiteItem { Scenario = scenario });
    }

    bool HasSelected() => Selected != null;

    /// <summary>[복사]: 같은 시나리오를 값만 바꿔 한 번 더 넣을 때.</summary>
    [RelayCommand(CanExecute = nameof(HasSelected))]
    void Copy() => Insert(Selected!.ToItem());

    [RelayCommand(CanExecute = nameof(HasSelected))]
    void Remove()
    {
        int i = Items.IndexOf(Selected!);
        Items.RemoveAt(i);
        Selected = Items.ElementAtOrDefault(Math.Min(i, Items.Count - 1));
        Changed();
    }

    bool CanMoveUp() => Selected != null && Items.IndexOf(Selected) > 0;

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    void MoveUp() => Move(-1);

    bool CanMoveDown() => Selected != null && Items.IndexOf(Selected) < Items.Count - 1;

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    void MoveDown() => Move(1);

    void Move(int by)
    {
        int i = Items.IndexOf(Selected!);
        Items.Move(i, i + by);
        Changed();
    }

    void Insert(SuiteItem item)
    {
        var added = new SuiteItemViewModel(item, _store, Changed);
        Items.Insert(Selected == null ? Items.Count : Items.IndexOf(Selected) + 1, added);
        Selected = added;
        Changed();
    }

    void Changed()
    {
        Number();
        IsDirty = ScenarioJson.Serialize(ToSuite()) != _saved;
    }

    void Number()
    {
        for (int i = 0; i < Items.Count; i++) Items[i].Number = i + 1;
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>실행할 시나리오 한 줄.</summary>
public sealed partial class SuiteItemViewModel : ObservableObject
{
    readonly ProjectStore _store;
    readonly Action _changed;

    [ObservableProperty] int number;
    [ObservableProperty] string scenario;

    /// <summary>처음 값이 다른 변수들 (예: LotId = LOT-002).</summary>
    [ObservableProperty] string inputsText = "";

    public SuiteItemViewModel(SuiteItem item, ProjectStore store, Action changed)
    {
        _store = store;
        _changed = changed;
        scenario = item.Scenario;
        foreach (var input in item.Inputs) Inputs.Add(new SuiteInputViewModel(input.Variable, "", input.Value, OnInput));
        ReadVariables();
    }

    /// <summary>시나리오의 변수마다 한 줄. 시나리오에서 없어진 변수는 값을 넣어 두었을 때만 남는다.</summary>
    public ObservableCollection<SuiteInputViewModel> Inputs { get; } = new();

    public SuiteItem ToItem() => new()
    {
        Scenario = Scenario,
        Inputs = Inputs.Where(input => input.Value.Length > 0).Select(input => new Assignment { Variable = input.Variable, Value = input.Value }).ToList(),
    };

    /// <summary>시나리오의 변수와 처음 값을 다시 읽는다. 여기서 넣은 값은 그대로 둔다.</summary>
    public void ReadVariables()
    {
        var values = new Dictionary<string, string>();
        foreach (var input in Inputs.Where(input => input.Value.Length > 0)) values[input.Variable] = input.Value;
        Inputs.Clear();
        foreach (var variable in _store.FindScenario(Scenario)?.Variables ?? new())
        {
            values.Remove(variable.Variable, out var value);
            Inputs.Add(new SuiteInputViewModel(variable.Variable, variable.Value, value ?? "", OnInput));
        }
        foreach (var (variable, value) in values) Inputs.Add(new SuiteInputViewModel(variable, "(없는 변수)", value, OnInput));
        ShowInputs();
    }

    partial void OnScenarioChanged(string value) => ReadVariables();

    void OnInput()
    {
        ShowInputs();
        _changed();
    }

    void ShowInputs() => InputsText = string.Join(", ", ToItem().Inputs);
}

/// <summary>변수 하나: 시나리오의 처음 값과, 이 줄에서만 쓸 값.</summary>
public sealed partial class SuiteInputViewModel : ObservableObject
{
    readonly Action _changed;

    /// <summary>비우면 시나리오의 처음 값을 쓴다.</summary>
    [ObservableProperty] string value;

    public SuiteInputViewModel(string variable, string start, string value, Action changed)
    {
        (Variable, Start, this.value, _changed) = (variable, start, value, changed);
    }

    public string Variable { get; }

    public string Start { get; }

    partial void OnValueChanged(string value) => _changed();
}
