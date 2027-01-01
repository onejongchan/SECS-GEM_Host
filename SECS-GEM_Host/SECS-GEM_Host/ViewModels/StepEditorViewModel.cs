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
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMap))]
    string preview = "";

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

    /// <summary>보낼 메시지에 맵이 들어 있다.</summary>
    public bool HasMap => MapViewModel.IsIn(Preview);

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

    public IReadOnlyList<Option<string>> NextTargets => _owner.Targets(Step, EndResult.Pass);

    public IReadOnlyList<Option<string>> ElseTargets => _owner.Targets(Step, EndResult.Fail);

    /// <summary>기다릴 메시지 예: 앞에서 보낸 W 메시지의 회신과 상대가 보내는 표준 메시지.</summary>
    public IReadOnlyList<string> ExpectSuggestions => _owner.ExpectSuggestions;

    partial void OnTitleChanged(string value) => Write(() => Step.Title = value.Trim(), nameof(Title));

    partial void OnMessageChanged(string value) => Write(() => Step.Message = value ?? "");

    partial void OnExpectChanged(string value) => Write(() => Step.Expect = (value ?? "").Trim().ToUpperInvariant(), nameof(Expect));

    partial void OnTimeoutChanged(string value) => Write(() => Step.Timeout = Number(value), nameof(Timeout));

    partial void OnSecondsChanged(string value) => Write(() => Step.Seconds = Number(value), nameof(Seconds));

    partial void OnAnyChanged(bool value) => Write(() => Step.Any = value);

    partial void OnResultChanged(EndResult value) => Write(() => Step.Result = value);

    partial void OnNextTargetChanged(string value) => Write(() => Step.Next = string.IsNullOrEmpty(value) ? null : value);

    partial void OnElseTargetChanged(string value) => Write(() => Step.Else = string.IsNullOrEmpty(value) ? null : value);

    partial void OnBreakpointChanged(bool value) => Write(() => Step.Breakpoint = value);

    [RelayCommand]
    void AddCondition()
    {
        var (left, right) = IsWait ? UsualItem() : ("{변수}", "0");
        var condition = new Condition { Left = left, Op = CompareOp.Equal, Right = right };
        Step.Conditions.Add(condition);
        Conditions.Add(new ConditionRow(condition, this));
        Changed();
    }

    // 보통 확인하는 항목과 기준값. 회신은 결과 코드 0, 이벤트와 알람은 CEID와 ALID다.
    // 이벤트 번호는 장비마다 달라서 이전 실행에서 받은 것을 넣고, 없으면 비워 둔다 ([검사]가 넣으라고 알린다)
    (string Left, string Right) UsualItem()
    {
        ScenarioText.TryParseName(Step.Expect, out byte s, out byte f);
        if (ReplyCode.Of(s, f) is { } code) return ($"{{{code.Path}}}", "0");
        string path = (s, f) is (5, 1) or (6, 3) or (6, 11) or (6, 13) ? "2" : "1";
        var sample = _owner.SampleMessage(Step);
        return ($"{{{path}}}", sample.Received && ScenarioText.Find(sample.Message?.Item, path) is { } item ? ScenarioText.ValueText(item) : "");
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
        var values = new ScenarioValues(null, name => run.Variables.FirstOrDefault(v => v.Variable == name)?.Value, id => ScenariosViewModel.MessageOf(run, _owner.Working?.Find(id)));
        var passed = new List<bool>();
        foreach (var row in Conditions)
        {
            var j = values.Judge(row.Condition);
            passed.Add(j.Passed);
            row.Check = j.Actual.Length == 0 && j.Note.Length > 0 ? j.Note // 값을 못 구한 이유
                : $"{(j.Passed ? "참" : "거짓")}: {(j.Code.Length > 0 ? j.Code + ", 기준값" : j.Actual)} {ScenarioText.Symbol(j.Op)} {j.Expected}{(j.Note.Length > 0 ? $" ({j.Note})" : "")}";
        }
        bool all = Any ? passed.Any(p => p) : passed.All(p => p);
        CheckResult = Conditions.Count == 0 ? "조건이 없습니다." : $"{run.Id} 값으로 {(all ? "참" : "거짓")}";
    }

    [RelayCommand]
    void OpenMessage() => _owner.OpenMessage(Message);

    [RelayCommand]
    void ShowMap() => _owner.ShowMap(IsSend ? Preview : _owner.SampleMessage(Step).Message?.ToString() ?? "");

    [RelayCommand]
    void Delete() => _owner.DeleteStepCommand.Execute(null);

    /// <summary>고친 것을 알린다. typing은 글을 친 입력칸: 이어서 친 글은 한 번에 취소한다.</summary>
    internal void Changed(object? typing = null)
    {
        if (_loading) return;
        _owner.StepChanged(typing);
        Refresh();
    }

    /// <summary>미리보기와 항목 경로 힌트.</summary>
    public void Refresh()
    {
        Preview = IsSend ? _owner.PreviewMessage(Step.Message) : "";
        Hints.Clear();
        if (IsWait)
        {
            var (source, message, _) = _owner.SampleMessage(Step);
            HintSource = source;
            foreach (var (path, item) in ScenarioText.WalkMaps(message?.Item))
                Hints.Add(new PathHint($"{{{path}}}", item.Format == SecsFormat.L ? $"L [{item.Count}]" : ScenarioText.ValueText(item), item.Format.ToString(), NameOf(path)) { Map = SubstrateMap.Find(item) });
        }
        else if (IsIf || Step.Kind == StepKind.SetVariable)
        {
            var run = _owner.LastRun();
            HintSource = run == null ? "아직 실행하지 않아 값이 없습니다." : $"{run.Id}에서 끝났을 때 값";
            foreach (var name in _owner.VariableNames())
                Hints.Add(new PathHint($"{{{name}}}", run?.Variables.FirstOrDefault(v => v.Variable == name)?.Value ?? "", "변수", name));
        }
    }

    void Write(Action change, string? typing = null)
    {
        if (_loading) return;
        change();
        Changed(typing == null ? null : (this, typing));
    }

    // 3.1.2는 V3_1_2, 맵의 값 4.1.2.Bin(0002)는 MapBin0002
    static string NameOf(string path) => path.LastIndexOf('.') is var dot && path[(dot + 1)..] is var last && char.IsLetter(last[0]) ? "Map" + string.Concat(last.Where(char.IsLetterOrDigit)) : "V" + path.Replace('.', '_');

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
        _owner.Changed((this, nameof(Left)));
    }

    partial void OnOpChanged(CompareOp value)
    {
        Condition.Op = value;
        _owner.Changed();
    }

    partial void OnRightChanged(string value)
    {
        Condition.Right = value;
        _owner.Changed((this, nameof(Right)));
    }
}

/// <summary>변수 = 값 한 줄 (단계의 변수 설정, 시나리오 변수의 처음 값).</summary>
public sealed partial class AssignmentRow : ObservableObject
{
    readonly Action<object> _changed;

    [ObservableProperty] string variable;
    [ObservableProperty] string value;

    /// <param name="changed">글을 친 입력칸을 받는다.</param>
    public AssignmentRow(Assignment assignment, Action<object> changed)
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
        _changed((this, nameof(Variable)));
    }

    partial void OnValueChanged(string value)
    {
        Assignment.Value = value;
        _changed((this, nameof(Value)));
    }
}

/// <summary>경로 힌트: {3.1.2.3} = 0.053 (F8).</summary>
public sealed record PathHint(string Placeholder, string Value, string Format, string SuggestedName)
{
    /// <summary>항목에 든 맵. 맵이 아니면 null.</summary>
    public SubstrateMap? Map { get; init; }

    /// <summary>표에 보일 값. 맵의 XML은 길어서 크기와 양품 수를 보인다.</summary>
    public string Text => Map?.Summary ?? Value;
}
