using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using SecsGem.Simulation.Scenarios;

namespace SECS_GEM_Host.ViewModels;

/// <summary>
/// 실행 화면: 실행 중이면 진행 알림으로, 끝난 실행(이력)이면 기록으로 채운다.
/// 통신 로그·판정·변수와, 흐름도에서 고른 단계의 판정 근거(기준값·실제값·차이·경로)를 보인다.
/// </summary>
public sealed partial class RunViewModel : ObservableObject
{
    readonly Dictionary<string, StepResult> _last = new();
    readonly FlowViewModel _flow;
    readonly DateTime _started = DateTime.Now;
    DispatcherTimer? _timer;

    [ObservableProperty] RunOutcome outcome = RunOutcome.Running;

    /// <summary>끝난 뒤 한 줄 결과 (실행 중에는 비어 있다).</summary>
    [ObservableProperty] string summary = "";

    /// <summary>실행 중에 지금 하는 일 (끝나면 비운다).</summary>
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

    public string OutcomeText => Options.OutcomeText(Outcome);

    /// <summary>어느 실행인지: 번호, 시작 시각, 시나리오 버전.</summary>
    public string Title => Record == null ? $"v{Scenario.Version}" : $"{Record.Id}  {Record.Started:yyyy-MM-dd HH:mm:ss}  v{Record.ScenarioVersion}";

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
                Log.Add(new LogRow(update.Entry!, Scenario.Role));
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
                Status = $"{update.StepId}단계 앞에서 멈춤";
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
        Outcome = record.Outcome;
        Summary = Options.Summary(record);
        Elapsed = Options.Duration(record.Seconds);
        Status = "";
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
        _flow.MarkProblem(record.ProblemStep);
        foreach (var entry in record.Log) Log.Add(new LogRow(entry, record.Role));
        var inputs = record.Inputs.ToDictionary(v => v.Variable, v => v.Value);
        foreach (var v in record.Variables) Variables.Add(new VariableRow(v.Variable, v.Value, inputs.TryGetValue(v.Variable, out var start) ? start : ""));
        OnPropertyChanged(nameof(Title));
        UpdateCounts();
        ShowStep(_flow.SelectedNode?.Id ?? record.ProblemStep);
    }

    /// <summary>흐름도에서 고른 단계의 판정 근거.</summary>
    public void ShowStep(string? stepId)
    {
        var step = Scenario.Find(stepId);
        Detail = step == null ? null : new StepDetailViewModel(step, _last.GetValueOrDefault(step.Id));
    }

    void SetVariable(Assignment variable, bool changed = true)
    {
        if (Variables.FirstOrDefault(v => v.Name == variable.Variable) is { } row) row.Value = variable.Value;
        else Variables.Add(new VariableRow(variable.Variable, variable.Value, changed ? "" : variable.Value));
    }

    void UpdateCounts()
    {
        int wrong = Judgements.Count(j => !j.Passed);
        Counts = $"송신 {Log.Count(l => l.Sent)}  수신 {Log.Count(l => !l.Sent)}  판정 {Judgements.Count}" + (wrong > 0 ? $" (거짓 {wrong})" : "");
    }
}

/// <summary>고른 단계 하나의 결과와 판정 근거.</summary>
public sealed class StepDetailViewModel
{
    const double ScaleWidth = 300, ScaleLower = ScaleWidth * 0.25, ScaleUpper = ScaleWidth * 0.75;

    public StepDetailViewModel(ScenarioStep step, StepResult? result)
    {
        StepId = step.Id;
        Header = $"{step.Id} {Options.KindText(step.Kind)}";
        Title = step.Title;
        Outcome = result?.Outcome;
        OutcomeText = result == null ? "실행되지 않음" : (step.Kind, result.Outcome) switch
        {
            (_, StepOutcome.Running) => "실행 중",
            (StepKind.End, StepOutcome.Passed) => "PASS로 끝남",
            (StepKind.End, _) => "FAIL로 끝남",
            (_, StepOutcome.Passed) => $"{(step.Kind == StepKind.If ? "참" : "성공")}, {(step.Next == null ? "PASS로 끝남" : $"{step.Next}단계로")}",
            (_, StepOutcome.Branched) => $"{(step.Kind == StepKind.If ? "거짓" : "실패")}, {step.Else}단계로",
            _ => $"{(step.Kind == StepKind.If ? "거짓" : "실패")}, FAIL로 끝남",
        };
        Detail = result is { Judgements.Count: 0 } && step.Kind != StepKind.End ? result.Detail : ""; // 판정이 있으면 표에 다 있다
        Message = result?.Message ?? "";
        Judgements = result?.Judgements.Select(j => new JudgementRow(step.Id, j)).ToList() ?? new();
        Values = result?.Values.Select(v => $"{v.Variable} = {v.Value}").ToList() ?? new();
        Seconds = result == null ? "" : $"{result.Started:HH:mm:ss.fff}, {Options.Duration(result.Seconds)}";

        if (result is not { Judgements.Count: > 0 }) return;
        Note = result.Outcome == StepOutcome.Passed ? result.Code
            : string.Join(Environment.NewLine, result.Judgements.Where(j => !j.Passed).Select(j => j.Reason()).Where(text => text.Length > 0).Distinct());
        // 같은 값의 하한(>=, >)과 상한(<=, <) 조건이 있으면 눈금으로 보인다
        var lower = result.Judgements.FirstOrDefault(j => j.Op is CompareOp.GreaterOrEqual or CompareOp.Greater && ScenarioText.TryNumber(j.Expected, out _));
        var upper = result.Judgements.FirstOrDefault(j => j.Op is CompareOp.LessOrEqual or CompareOp.Less && j.Left == lower?.Left && ScenarioText.TryNumber(j.Expected, out _));
        if (lower == null || upper == null || !ScenarioText.TryNumber(lower.Actual, out var actual)) return;
        ScenarioText.TryNumber(lower.Expected, out var min);
        ScenarioText.TryNumber(upper.Expected, out var max);
        if (max <= min) return;
        HasRange = true;
        (Lower, Upper, Actual) = (lower.Expected, upper.Expected, lower.Actual);
        InRange = lower.Passed && upper.Passed;
        if (InRange && Note.Length == 0) Note = "범위 안";
        double position = ScaleLower + (ScaleUpper - ScaleLower) * (double)((actual - min) / (max - min)); // 허용 범위는 눈금 가운데 절반
        MarkerX = Math.Clamp(position, 0, ScaleWidth);
    }

    public string StepId { get; }

    public string Header { get; }

    public string Title { get; }

    public StepOutcome? Outcome { get; }

    public string OutcomeText { get; }

    public string Detail { get; }

    public string Message { get; }

    public List<JudgementRow> Judgements { get; }

    public List<string> Values { get; }

    public string Seconds { get; }

    /// <summary>실패면 틀린 판정의 이유(얼마나 벗어났는지, 회신 코드의 뜻), 성공이면 회신 코드의 뜻이나 "범위 안".</summary>
    public string Note { get; } = "";

    /// <summary>범위 판정이면 눈금(하한, 상한, 받은 값)을 그린다.</summary>
    public bool HasRange { get; }

    public string Lower { get; } = "";

    public string Upper { get; } = "";

    public string Actual { get; } = "";

    public bool InRange { get; }

    public double MarkerX { get; }
}

/// <summary>통신 로그 한 줄.</summary>
public sealed partial class LogRow : ObservableObject
{
    [ObservableProperty] string stepId = "";
    [ObservableProperty] string result = "";

    public LogRow(CommEntry entry, ScenarioRole role)
    {
        Entry = entry;
        Direction = entry.Sent == (role == ScenarioRole.Host) ? "H → E" : "H ← E";
        Refresh();
    }

    public CommEntry Entry { get; }

    public string Time => Entry.Time.ToString("HH:mm:ss.fff");

    public bool Sent => Entry.Sent;

    /// <summary>SEMI 문서처럼 호스트(H)와 장비(E)로 쓴 방향.</summary>
    public string Direction { get; }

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

/// <summary>판정 표 한 줄.</summary>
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
        Note = j.Reason();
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
