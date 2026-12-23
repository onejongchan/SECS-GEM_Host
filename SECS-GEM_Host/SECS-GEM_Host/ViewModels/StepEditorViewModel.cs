using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem;
using SecsGem.Simulation;
using SecsGem.Simulation.Scenarios;

namespace SECS_GEM_Host.ViewModels;

/// <summary>
/// 흐름 편집 화면의 오른쪽: 고른 단계의 설정. 고치면 바로 편집 사본(시나리오)에 쓰고 흐름도를 다시 그린다.
/// 수신 대기는 받은 메시지의 항목 경로를 보여 주어 조건·변수로 바로 넣을 수 있고, IF는 이전 실행값으로 판정해 볼 수 있다.
/// </summary>
public sealed partial class StepEditorViewModel : ObservableObject
{
    readonly ScenariosViewModel _owner;
    bool _loading;

    [ObservableProperty] string title;
    [ObservableProperty] string message;
    [ObservableProperty] string expect;
    [ObservableProperty] string timeout;
    [ObservableProperty] string seconds;
    [ObservableProperty] bool any;
    [ObservableProperty] EndResult result;
    [ObservableProperty] string nextTarget;
    [ObservableProperty] string elseTarget;
    [ObservableProperty] bool breakpoint;

    /// <summary>[단계 추가]로 넣는 단계를 거짓(실패) 쪽에 둔다. 단계를 고를 때마다 꺼진 채로 시작한다.</summary>
    [ObservableProperty] bool addToElse;
    [ObservableProperty] string preview = "";
    [ObservableProperty] string hintSource = "";
    [ObservableProperty] string checkResult = "";

    public StepEditorViewModel(ScenarioStep step, ScenariosViewModel owner)
    {
        Step = step;
        _owner = owner;
        _loading = true;
        title = step.Title;
        message = step.Message;
        expect = step.Expect;
        timeout = step.Timeout.ToString(CultureInfo.InvariantCulture);
        seconds = step.Seconds.ToString(CultureInfo.InvariantCulture);
        any = step.Any;
        result = step.Result;
        nextTarget = step.Next ?? "";
        elseTarget = step.Else ?? "";
        breakpoint = step.Breakpoint;
        foreach (var c in step.Conditions) Conditions.Add(new ConditionRow(c, this));
        foreach (var a in step.Set) Assignments.Add(new AssignmentRow(a, Changed));
        _loading = false;
        Refresh();
    }

    public ScenarioStep Step { get; }

    public string Header => $"{Step.Id} {Options.KindText(Step.Kind)}";

    public bool IsSend => Step.Kind == StepKind.Send;

    public bool IsWait => Step.Kind == StepKind.Wait;

    public bool IsIf => Step.Kind == StepKind.If;

    public bool IsDelay => Step.Kind == StepKind.Delay;

    public bool IsEnd => Step.Kind == StepKind.End;

    public bool HasConditions => Step.Kind is StepKind.Wait or StepKind.If;

    public bool HasAssignments => Step.Kind is StepKind.Wait or StepKind.SetVariable;

    public bool HasNext => Step.Kind != StepKind.End;

    public bool HasElse => Step.Kind is StepKind.Send or StepKind.Wait or StepKind.If;

    public string NextLabel => IsIf ? "참" : HasElse ? "성공" : "다음";

    public string ElseLabel => IsIf ? "거짓" : IsWait ? "실패, 시간 초과" : "실패";

    public string AddToElseLabel => IsIf ? "거짓 쪽에 추가" : "실패 쪽에 추가";

    public string ConditionHelp => IsIf
        ? "변수 {KerfWidth}, 다른 단계 메시지의 항목 {03:3.1.2.3}을 비교합니다. 둘 다 숫자면 숫자로 비교합니다."
        : "받은 메시지의 항목 {2}, {3.1.2.3}을 비교합니다. 1차 메시지는 조건에 맞는 것만 받고, 회신은 조건이 틀리면 실패입니다.";

    public string AssignmentHelp => IsWait
        ? "받은 메시지 값을 변수에 저장합니다 (예: KerfWidth = {3.1.2.3})."
        : "'='로 시작하면 계산합니다 (예: = {Count} + 1).";

    public ObservableCollection<ConditionRow> Conditions { get; } = new();

    public ObservableCollection<AssignmentRow> Assignments { get; } = new();

    public string HintTitle => IsWait ? "받은 메시지의 항목" : "쓸 수 있는 변수";

    public string HintHeader => IsWait ? "경로" : "이름";

    /// <summary>수신 대기: 메시지의 항목 경로와 값. IF: 쓸 수 있는 변수와 이전 실행값.</summary>
    public ObservableCollection<PathHint> Hints { get; } = new();

    public IReadOnlyList<Option<CompareOp>> Ops => Options.Ops;

    public IReadOnlyList<Option<EndResult>> Results => Options.Results;

    public IReadOnlyList<string> MessageNames => _owner.MessageNames;

    public IReadOnlyList<Option<string>> Targets => _owner.Targets(Step);

    /// <summary>기다릴 메시지 예: 앞에서 보낸 W 메시지의 회신과 상대가 보내는 표준 메시지.</summary>
    public IReadOnlyList<string> ExpectSuggestions => _owner.ExpectSuggestions;

    partial void OnTitleChanged(string value) => Write(() => Step.Title = value.Trim());

    partial void OnMessageChanged(string value) => Write(() => Step.Message = value ?? "");

    partial void OnExpectChanged(string value) => Write(() => Step.Expect = (value ?? "").Trim().ToUpperInvariant());

    partial void OnTimeoutChanged(string value) => Write(() => Step.Timeout = Number(value));

    partial void OnSecondsChanged(string value) => Write(() => Step.Seconds = Number(value));

    partial void OnAnyChanged(bool value) => Write(() => Step.Any = value);

    partial void OnResultChanged(EndResult value) => Write(() => Step.Result = value);

    partial void OnNextTargetChanged(string value) => Write(() => Step.Next = string.IsNullOrEmpty(value) ? null : value);

    partial void OnElseTargetChanged(string value) => Write(() => Step.Else = string.IsNullOrEmpty(value) ? null : value);

    partial void OnBreakpointChanged(bool value) => Write(() => Step.Breakpoint = value);

    [RelayCommand]
    void AddCondition()
    {
        var condition = new Condition { Left = IsWait ? "{1}" : "{변수}", Op = CompareOp.Equal, Right = "0" };
        Step.Conditions.Add(condition);
        Conditions.Add(new ConditionRow(condition, this));
        Changed();
    }

    [RelayCommand]
    void RemoveCondition(ConditionRow row)
    {
        Step.Conditions.Remove(row.Condition);
        Conditions.Remove(row);
        Changed();
    }

    [RelayCommand]
    void AddAssignment()
    {
        var assignment = new Assignment { Variable = "", Value = IsWait ? "{1}" : "" };
        Step.Set.Add(assignment);
        Assignments.Add(new AssignmentRow(assignment, Changed));
        Changed();
    }

    [RelayCommand]
    void RemoveAssignment(AssignmentRow row)
    {
        Step.Set.Remove(row.Assignment);
        Assignments.Remove(row);
        Changed();
    }

    /// <summary>항목·변수를 조건으로: {경로} == 지금 값.</summary>
    [RelayCommand]
    void UseAsCondition(PathHint hint)
    {
        var condition = new Condition { Left = hint.Placeholder, Op = CompareOp.Equal, Right = hint.Value };
        Step.Conditions.Add(condition);
        Conditions.Add(new ConditionRow(condition, this));
        Changed();
    }

    /// <summary>항목을 변수에 저장: 이름 = {경로}.</summary>
    [RelayCommand]
    void UseAsVariable(PathHint hint)
    {
        var assignment = new Assignment { Variable = hint.SuggestedName, Value = hint.Placeholder };
        Step.Set.Add(assignment);
        Assignments.Add(new AssignmentRow(assignment, Changed));
        Changed();
    }

    /// <summary>이전 실행의 값으로 조건을 판정해 본다 (설계안의 "이전 실행값으로 확인").</summary>
    [RelayCommand]
    void CheckWithLastRun()
    {
        var run = _owner.LastRun();
        if (run == null)
        {
            CheckResult = "이 시나리오의 실행 기록이 없습니다. 한 번 실행한 뒤 확인하세요.";
            return;
        }
        var variables = run.Variables.ToDictionary(v => v.Variable, v => v.Value);
        var messages = new Dictionary<string, Item?>();
        Item? Body(string stepId)
        {
            if (!messages.TryGetValue(stepId, out var item))
            {
                var sml = run.Last(stepId)?.Message;
                try { item = string.IsNullOrEmpty(sml) ? null : SecsMessage.Parse(sml).Item; }
                catch (FormatException) { item = null; }
                messages[stepId] = item;
            }
            return item;
        }
        string? Lookup(string name)
        {
            int colon = name.IndexOf(':');
            if (colon > 0) return ScenarioText.Find(Body(name[..colon].Trim()), name[(colon + 1)..].Trim()) is { } i ? ScenarioText.ValueText(i) : null;
            if (ScenarioText.IsPath(name)) return ScenarioText.Find(Body(Step.Id), name) is { } own ? ScenarioText.ValueText(own) : null;
            return variables.GetValueOrDefault(name);
        }
        var passed = new List<bool>();
        foreach (var row in Conditions)
        {
            try
            {
                var actual = ScenarioText.Substitute(row.Left, Lookup);
                var expected = ScenarioText.Substitute(row.Right, Lookup);
                var (ok, note) = ScenarioText.Compare(actual, row.Op, expected);
                passed.Add(ok);
                row.Check = $"{(ok ? "참" : "거짓")}: {actual} {ScenarioText.Symbol(row.Op)} {expected}{(note.Length > 0 ? $" ({note})" : "")}";
            }
            catch (FormatException ex)
            {
                passed.Add(false);
                row.Check = ex.Message;
            }
        }
        bool all = Any ? passed.Any(p => p) : passed.All(p => p);
        CheckResult = Conditions.Count == 0 ? "조건이 없습니다." : $"{run.Id} 값으로 {(all ? "참" : "거짓")}";
    }

    [RelayCommand]
    void OpenMessage() => _owner.OpenMessage(Message);

    [RelayCommand]
    void Delete() => _owner.DeleteStep(Step);

    internal void Changed()
    {
        if (_loading) return;
        _owner.StepChanged();
        Refresh();
    }

    /// <summary>미리보기와 항목 경로 힌트.</summary>
    public void Refresh()
    {
        Preview = IsSend ? _owner.PreviewMessage(Step.Message) : "";
        Hints.Clear();
        if (IsWait)
        {
            var (source, message) = _owner.SampleMessage(Step);
            HintSource = source;
            foreach (var (path, item) in ScenarioText.Walk(message?.Item))
                Hints.Add(new PathHint($"{{{path}}}", item.Format == SecsFormat.L ? $"L [{item.Count}]" : ScenarioText.ValueText(item), item.Format.ToString(), "V" + path.Replace('.', '_')));
        }
        else if (IsIf || Step.Kind == StepKind.SetVariable)
        {
            var run = _owner.LastRun();
            HintSource = run == null ? "아직 실행하지 않아 값이 없습니다." : $"{run.Id}에서 끝났을 때 값";
            foreach (var name in _owner.VariableNames())
                Hints.Add(new PathHint($"{{{name}}}", run?.Variables.FirstOrDefault(v => v.Variable == name)?.Value ?? "", "변수", name));
        }
    }

    void Write(Action change)
    {
        if (_loading) return;
        change();
        Changed();
    }

    static double Number(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= 0 ? value : 0;
}

/// <summary>조건 한 줄 (왼쪽 값, 비교, 기준값).</summary>
public sealed partial class ConditionRow : ObservableObject
{
    readonly StepEditorViewModel _owner;

    [ObservableProperty] string left;
    [ObservableProperty] CompareOp op;
    [ObservableProperty] string right;
    [ObservableProperty] string check = "";

    public ConditionRow(Condition condition, StepEditorViewModel owner)
    {
        Condition = condition;
        _owner = owner;
        left = condition.Left;
        op = condition.Op;
        right = condition.Right;
    }

    public Condition Condition { get; }

    partial void OnLeftChanged(string value)
    {
        Condition.Left = value;
        _owner.Changed();
    }

    partial void OnOpChanged(CompareOp value)
    {
        Condition.Op = value;
        _owner.Changed();
    }

    partial void OnRightChanged(string value)
    {
        Condition.Right = value;
        _owner.Changed();
    }
}

/// <summary>변수 = 값 한 줄 (단계의 변수 설정, 시나리오 변수의 처음 값).</summary>
public sealed partial class AssignmentRow : ObservableObject
{
    readonly Action _changed;

    [ObservableProperty] string variable;
    [ObservableProperty] string value;

    public AssignmentRow(Assignment assignment, Action changed)
    {
        Assignment = assignment;
        _changed = changed;
        variable = assignment.Variable;
        value = assignment.Value;
    }

    public Assignment Assignment { get; }

    partial void OnVariableChanged(string value)
    {
        Assignment.Variable = value.Trim();
        _changed();
    }

    partial void OnValueChanged(string value)
    {
        Assignment.Value = value;
        _changed();
    }
}

/// <summary>경로 힌트: {3.1.2.3} = 0.053 (F8).</summary>
public sealed record PathHint(string Placeholder, string Value, string Format, string SuggestedName);
