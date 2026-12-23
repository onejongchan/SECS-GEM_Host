using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using SecsGem.Simulation.Scenarios;

namespace SECS_GEM_Host.ViewModels;

/// <summary>
/// 실행 화면: 실행 중이면 진행 알림으로, 끝난 실행(이력)이면 기록으로 채운다.
/// 통신 로그·판정 이력·변수 값과, 흐름도에서 고른 단계의 판정 근거(기준값·실제값·차이·경로)를 보인다.
/// </summary>
public sealed partial class RunViewModel : ObservableObject
{
    readonly Dictionary<string, StepResult> _last = new();
    readonly FlowViewModel _flow;
    readonly DateTime _started = DateTime.Now;
    DispatcherTimer? _timer;

    [ObservableProperty] string title = "실행 중";
    [ObservableProperty] RunOutcome outcome = RunOutcome.Running;
    [ObservableProperty] string summary = "";
    [ObservableProperty] string status = "";
    [ObservableProperty] string elapsed = "";
    [ObservableProperty] string counts = "";
    [ObservableProperty] LogRow? selectedLog;
    [ObservableProperty] StepDetailViewModel? detail;

    /// <summary>실행 중인 화면.</summary>
    public RunViewModel(Scenario scenario, FlowViewModel flow)
    {
        Scenario = scenario;
        _flow = flow;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => Elapsed = $"{(DateTime.Now - _started).TotalSeconds:0.0}초", Dispatcher.CurrentDispatcher);
        _timer.Start();
        Status = "시작";
    }

    /// <summary>끝난 실행 (실행 이력에서 열기).</summary>
    public RunViewModel(RunRecord record, Scenario scenario, FlowViewModel flow)
    {
        Scenario = scenario;
        _flow = flow;
        Finish(record);
    }

    /// <summary>실행한 시나리오 (이력이면 그때의 시나리오).</summary>
    public Scenario Scenario { get; }

    public RunRecord? Record { get; private set; }

    public ObservableCollection<LogRow> Log { get; } = new();

    public ObservableCollection<JudgementRow> Judgements { get; } = new();

    public ObservableCollection<VariableRow> Variables { get; } = new();

    public string OutcomeText => Outcome switch
    {
        RunOutcome.Running => "실행 중",
        RunOutcome.Passed => "검증 통과",
        RunOutcome.Failed => "검증 실패",
        _ => "중지됨",
    };

    public string Subtitle => Record == null
        ? $"시나리오 v{Scenario.Version} · {Options.RoleText(Scenario.Role)}"
        : $"시나리오 v{Record.ScenarioVersion} · {Options.RoleText(Record.Role)} · {Record.Started:yyyy-MM-dd HH:mm:ss}";

    partial void OnOutcomeChanged(RunOutcome value) => OnPropertyChanged(nameof(OutcomeText));

    // 로그 줄을 고르면 그 단계를 흐름도에서 고른다
    partial void OnSelectedLogChanged(LogRow? value)
    {
        if (value != null && value.StepId.Length > 0) _flow.Select(value.StepId);
    }

    /// <summary>진행 알림 (UI 스레드에서).</summary>
    public void Apply(RunUpdate update)
    {
        switch (update.Event)
        {
            case RunEvent.StepStarted:
                _flow.MarkStarted(update.Step!);
                Status = $"{update.Step!.StepId}단계 실행 중";
                break;
            case RunEvent.StepFinished:
                var step = update.Step!;
                _last[step.StepId] = step;
                _flow.MarkFinished(step);
                foreach (var j in step.Judgements) Judgements.Add(new JudgementRow(step.StepId, j));
                if (Detail?.StepId == step.StepId) ShowStep(step.StepId);
                break;
            case RunEvent.LogAdded:
                Log.Add(new LogRow(update.Entry!));
                break;
            case RunEvent.LogChanged:
                Log.FirstOrDefault(row => row.Entry == update.Entry)?.Refresh();
                break;
            case RunEvent.VariableChanged:
                SetVariable(update.Variable!);
                break;
            case RunEvent.Paused:
                _flow.MarkPaused(update.StepId);
                _flow.Select(update.StepId);
                Status = $"{update.StepId}단계 앞에서 멈춤 — [한 단계] 또는 [계속]";
                break;
            case RunEvent.Resumed:
                if (_flow.Node(update.StepId) is { State: NodeState.Paused } node) node.State = NodeState.Pending;
                Status = "실행 중";
                break;
        }
        UpdateCounts();
    }

    /// <summary>시작할 때 변수값.</summary>
    public void SetInputs(IEnumerable<Assignment> inputs)
    {
        foreach (var input in inputs) SetVariable(input, changed: false);
    }

    /// <summary>끝났다: 기록으로 화면을 다시 채운다 (알림이 늦게 와도 기록이 기준).</summary>
    public void Finish(RunRecord record)
    {
        _timer?.Stop();
        _timer = null;
        Record = record;
        Title = record.Id.Length > 0 ? record.Id : "실행";
        Outcome = record.Outcome;
        Summary = record.Summary;
        Elapsed = Options.Duration(record.Seconds);
        Status = record.Outcome switch
        {
            RunOutcome.Passed => "끝까지 통과했습니다.",
            RunOutcome.Stopped => "사용자가 멈췄습니다.",
            _ => record.ProblemStep is { } problem ? $"문제 단계: {problem} — 흐름도의 빨간 단계를 눌러 판정 근거를 보세요." : "실패",
        };
        _last.Clear();
        Log.Clear();
        Judgements.Clear();
        Variables.Clear();
        _flow.ResetRun();
        foreach (var step in record.Steps)
        {
            _last[step.StepId] = step;
            _flow.MarkStarted(step);
            _flow.MarkFinished(step);
            foreach (var j in step.Judgements) Judgements.Add(new JudgementRow(step.StepId, j));
        }
        if (_flow.Node(record.ProblemStep) is { } problemNode) problemNode.IsProblem = true;
        foreach (var entry in record.Log) Log.Add(new LogRow(entry));
        var inputs = record.Inputs.ToDictionary(v => v.Variable, v => v.Value);
        foreach (var v in record.Variables) Variables.Add(new VariableRow(v.Variable, v.Value, inputs.TryGetValue(v.Variable, out var start) ? start : ""));
        OnPropertyChanged(nameof(Subtitle));
        UpdateCounts();
        ShowStep(_flow.SelectedNode?.Id ?? record.ProblemStep);
    }

    /// <summary>흐름도에서 고른 단계의 판정 근거.</summary>
    public void ShowStep(string? stepId)
    {
        var step = Scenario.Find(stepId);
        Detail = step == null ? null : new StepDetailViewModel(step, _last.GetValueOrDefault(step.Id));
    }

    public StepResult? LastResult(string stepId) => _last.GetValueOrDefault(stepId);

    void SetVariable(Assignment variable, bool changed = true)
    {
        if (Variables.FirstOrDefault(v => v.Name == variable.Variable) is { } row) row.Value = variable.Value;
        else Variables.Add(new VariableRow(variable.Variable, variable.Value, changed ? "" : variable.Value));
    }

    void UpdateCounts() => Counts = $"송신 {Log.Count(l => l.Sent)} · 수신 {Log.Count(l => !l.Sent)} · 판정 {Judgements.Count} (거짓 {Judgements.Count(j => !j.Passed)})";
}

/// <summary>고른 단계 하나의 결과와 판정 근거.</summary>
public sealed class StepDetailViewModel
{
    const double BarWidth = 280;

    public StepDetailViewModel(ScenarioStep step, StepResult? result)
    {
        StepId = step.Id;
        Header = $"{step.Id} {Options.KindText(step.Kind)}" + (step.Title.Length > 0 ? $" — {step.Title}" : "");
        Outcome = result?.Outcome;
        OutcomeText = result == null ? "실행되지 않음" : (step.Kind, result.Outcome) switch
        {
            (_, StepOutcome.Running) => "실행 중",
            (StepKind.If, StepOutcome.Passed) => $"참 경로 → {step.Next ?? "끝 (PASS)"}",
            (StepKind.If, StepOutcome.Branched) => $"거짓 경로 → {step.Else}",
            (StepKind.If, _) => "거짓 — 갈 곳이 없어 FAIL",
            (StepKind.End, StepOutcome.Passed) => "PASS로 끝남",
            (StepKind.End, _) => "FAIL로 끝남",
            (_, StepOutcome.Passed) => $"성공 → {step.Next ?? "끝 (PASS)"}",
            (_, StepOutcome.Branched) => $"실패 경로 → {step.Else}",
            _ => "실패 — 여기서 FAIL",
        };
        Detail = result?.Detail ?? "";
        Message = result?.Message ?? "";
        Judgements = result?.Judgements.Select(j => new JudgementRow(step.Id, j)).ToList() ?? new();
        Values = result?.Values.Select(v => $"{v.Variable} = {v.Value}").ToList() ?? new();
        Seconds = result == null ? "" : $"{result.Started:HH:mm:ss.fff} · {Options.Duration(result.Seconds)}";

        // 같은 값의 하한(>=, >)과 상한(<=, <) 조건이 있으면 범위 막대로 보인다
        if (result == null) return;
        var lower = result.Judgements.FirstOrDefault(j => j.Op is CompareOp.GreaterOrEqual or CompareOp.Greater && ScenarioText.TryNumber(j.Expected, out _));
        var upper = result.Judgements.FirstOrDefault(j => j.Op is CompareOp.LessOrEqual or CompareOp.Less && j.Left == lower?.Left && ScenarioText.TryNumber(j.Expected, out _));
        if (lower == null || upper == null || !ScenarioText.TryNumber(lower.Actual, out var actual)) return;
        ScenarioText.TryNumber(lower.Expected, out var min);
        ScenarioText.TryNumber(upper.Expected, out var max);
        if (max <= min) return;
        HasRange = true;
        RangeText = $"허용 범위 {lower.Expected} – {upper.Expected}";
        ActualText = $"받은 값 {lower.Actual}";
        InRange = actual >= min && actual <= max;
        RangeNote = InRange ? "범위 안" : (lower.Passed ? upper.Note : lower.Note).Replace("높음", "높습니다").Replace("낮음", "낮습니다");
        double position = 0.25 + 0.5 * (double)((actual - min) / (max - min)); // 범위는 막대 가운데 절반
        MarkerX = Math.Clamp(position, 0.02, 0.98) * BarWidth;
    }

    public string StepId { get; }

    public string Header { get; }

    public StepOutcome? Outcome { get; }

    public string OutcomeText { get; }

    public string Detail { get; }

    public string Message { get; }

    public List<JudgementRow> Judgements { get; }

    public List<string> Values { get; }

    public string Seconds { get; }

    public bool HasRange { get; }

    public string RangeText { get; } = "";

    public string ActualText { get; } = "";

    public string RangeNote { get; } = "";

    public bool InRange { get; }

    public double MarkerX { get; }

    public double RangeLeft => BarWidth * 0.25;

    public double RangeWidth => BarWidth * 0.5;
}

/// <summary>통신 로그 한 줄.</summary>
public sealed partial class LogRow : ObservableObject
{
    [ObservableProperty] string stepId = "";
    [ObservableProperty] string result = "";

    public LogRow(CommEntry entry)
    {
        Entry = entry;
        Refresh();
    }

    public CommEntry Entry { get; }

    public string Time => Entry.Time.ToString("HH:mm:ss.fff");

    public bool Sent => Entry.Sent;

    public string Direction => Entry.Sent ? "송신 →" : "← 수신";

    public string Message => Entry.Message;

    public string Data => Entry.Data;

    public string Sml => Entry.Sml;

    /// <summary>T3 초과, 중단(F0) 같은 이상.</summary>
    public bool IsProblem => Result.Contains("초과") || Result.Contains("중단") || Result.Contains("못 받음");

    public void Refresh()
    {
        StepId = Entry.StepId;
        Result = Entry.Result;
        OnPropertyChanged(nameof(IsProblem));
    }
}

/// <summary>판정 이력 한 줄.</summary>
public sealed class JudgementRow
{
    public JudgementRow(string stepId, Judgement j)
    {
        StepId = stepId;
        Condition = j.Condition;
        Left = j.Left;
        Actual = j.Actual;
        Op = ScenarioText.Symbol(j.Op);
        Expected = j.Expected;
        Passed = j.Passed;
        Note = j.Note;
    }

    public string StepId { get; }

    public string Condition { get; }

    public string Left { get; }

    public string Actual { get; }

    public string Op { get; }

    public string Expected { get; }

    public bool Passed { get; }

    public string ResultText => Passed ? "참" : "거짓";

    public string Note { get; }
}

/// <summary>변수 값 한 줄. 처음 값과 다르면 강조한다.</summary>
public sealed partial class VariableRow : ObservableObject
{
    [ObservableProperty] string value;

    public VariableRow(string name, string value, string start)
    {
        Name = name;
        this.value = value;
        Start = start;
    }

    public string Name { get; }

    public string Start { get; }

    public bool Changed => Value != Start;

    partial void OnValueChanged(string value) => OnPropertyChanged(nameof(Changed));
}
