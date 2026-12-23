using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>
/// "실행 이력": 지난 실행 목록과 두 실행 비교 (단계 결과, 변수, 입력값의 차이).
/// 실행 화면으로 열거나 문제 단계로 가고, 그때의 입력값을 불러와 다시 실행할 수 있다.
/// </summary>
public sealed partial class HistoryViewModel : ObservableObject
{
    const string All = "(전체)";
    readonly ProjectStore _store;
    readonly ScenariosViewModel _scenarios;
    readonly IDialogs _dialogs;

    [ObservableProperty] string filter = All;
    [ObservableProperty] RunRecord? selected;
    [ObservableProperty] RunRecord? baseline;
    [ObservableProperty] string conclusion = "";

    public HistoryViewModel(ProjectStore store, ScenariosViewModel scenarios, IDialogs dialogs)
    {
        _store = store;
        _scenarios = scenarios;
        _dialogs = dialogs;
        store.RunsChanged += () => Reload(newest: true); // 방금 끝난 실행을 보인다
        Reload();
    }

    public ObservableCollection<RunRecord> Runs { get; } = new();

    public ObservableCollection<string> ScenarioNames { get; } = new();

    /// <summary>비교 기준으로 고를 수 있는 실행 (같은 시나리오 먼저).</summary>
    public ObservableCollection<RunRecord> Candidates { get; } = new();

    public ObservableCollection<CompareRow> Rows { get; } = new();

    public string BaselineHeader => Baseline == null ? "비교 기준" : $"기준 {Baseline.Id} ({Outcome(Baseline.Outcome)})";

    public string SelectedHeader => Selected == null ? "이번 실행" : $"이번 {Selected.Id} ({Outcome(Selected.Outcome)})";

    partial void OnFilterChanged(string value) => Reload();

    partial void OnSelectedChanged(RunRecord? value)
    {
        Candidates.Clear();
        if (value != null)
            foreach (var run in _store.Runs.Where(r => r != value).OrderBy(r => r.Scenario == value.Scenario ? 0 : 1).ThenByDescending(r => r.Started))
                Candidates.Add(run);
        // 기본 비교 기준: 같은 시나리오의 앞선 실행 중 결과가 다른 것, 없으면 바로 앞 실행
        var earlier = _store.Runs.Where(r => r.Scenario == value?.Scenario && r.Started < value.Started).ToList();
        Baseline = earlier.FirstOrDefault(r => r.Outcome != value!.Outcome) ?? earlier.FirstOrDefault();
        Compare();
    }

    partial void OnBaselineChanged(RunRecord? value) => Compare();

    [RelayCommand]
    void OpenRun()
    {
        if (Selected != null) _scenarios.ShowRecord(Selected, null);
    }

    [RelayCommand]
    void GoToProblem()
    {
        if (Selected != null) _scenarios.ShowRecord(Selected, Selected.ProblemStep);
    }

    [RelayCommand]
    void LoadInputs()
    {
        if (Selected != null) _scenarios.LoadInputs(Selected);
    }

    /// <summary>[결과 내보내기]: 고른 실행을 CSV로 (엑셀에서 한글이 깨지지 않게 BOM을 붙인다).</summary>
    [RelayCommand]
    void Export()
    {
        if (Selected is not { } run) return;
        if (_dialogs.SaveFile($"{run.Id} {run.Scenario}.csv".Replace('/', '_'), "CSV (*.csv)|*.csv") is not { } file) return;
        var csv = new StringBuilder();
        void Line(params object?[] cells) => csv.AppendLine(string.Join(",", cells.Select(c => Quote(Convert.ToString(c, CultureInfo.InvariantCulture) ?? ""))));
        Line("실행", run.Id);
        Line("시나리오", run.Scenario, $"v{run.ScenarioVersion}");
        Line("역할", Options.RoleText(run.Role));
        Line("시작", run.Started.ToString("yyyy-MM-dd HH:mm:ss.fff"));
        Line("걸린 시간(초)", run.Seconds.ToString("0.000", CultureInfo.InvariantCulture));
        Line("결과", Outcome(run.Outcome), run.Summary);
        Line("문제 단계", run.ProblemStep);
        csv.AppendLine();
        Line("단계", "종류", "결과", "설명", "시작", "초");
        foreach (var s in run.Steps) Line(s.StepId, Options.KindText(s.Kind), s.Outcome, s.Detail, s.Started.ToString("HH:mm:ss.fff"), s.Seconds.ToString("0.000", CultureInfo.InvariantCulture));
        csv.AppendLine();
        Line("판정 단계", "조건", "실제값", "비교", "기준값", "결과", "차이");
        foreach (var s in run.Steps)
            foreach (var j in s.Judgements) Line(s.StepId, j.Condition, j.Actual, ScenarioText.Symbol(j.Op), j.Expected, j.Passed ? "참" : "거짓", j.Note);
        csv.AppendLine();
        Line("시간", "단계", "방향", "메시지", "값", "결과");
        foreach (var e in run.Log) Line(e.Time.ToString("HH:mm:ss.fff"), e.StepId, e.Sent ? "송신" : "수신", e.Message, e.Data, e.Result);
        csv.AppendLine();
        Line("변수", "처음 값", "끝 값");
        foreach (var v in run.Variables) Line(v.Variable, run.Inputs.FirstOrDefault(i => i.Variable == v.Variable)?.Value, v.Value);
        try
        {
            File.WriteAllText(file, csv.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            _dialogs.Info($"저장했습니다: {file}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _dialogs.Info($"저장하지 못했습니다: {ex.Message}"); }
    }

    void Reload(bool newest = false)
    {
        var keep = newest ? null : Selected?.Id;
        var names = _store.Runs.Select(r => r.Scenario).Distinct().Order().ToList();
        if (!ScenarioNames.SequenceEqual(names.Prepend(All)))
        {
            ScenarioNames.Clear();
            foreach (var name in names.Prepend(All)) ScenarioNames.Add(name);
        }
        Runs.Clear();
        foreach (var run in _store.Runs.Where(r => Filter == All || r.Scenario == Filter)) Runs.Add(run);
        Selected = Runs.FirstOrDefault(r => r.Id == keep) ?? Runs.FirstOrDefault();
    }

    void Compare()
    {
        Rows.Clear();
        OnPropertyChanged(nameof(BaselineHeader));
        OnPropertyChanged(nameof(SelectedHeader));
        if (Selected is not { } b)
        {
            Conclusion = "실행 기록이 없습니다. 시나리오를 실행하면 여기에 쌓입니다.";
            return;
        }
        var a = Baseline;
        Rows.Add(new CompareRow("결과", "판정", a == null ? "" : Outcome(a.Outcome), Outcome(b.Outcome), a != null && a.Outcome != b.Outcome ? "다름" : ""));
        Rows.Add(new CompareRow("결과", "걸린 시간", a == null ? "" : Options.Duration(a.Seconds), Options.Duration(b.Seconds), ""));

        var order = (b.Snapshot?.Steps.Select(s => s.Id) ?? Enumerable.Empty<string>())
            .Concat(b.Steps.Select(s => s.StepId)).Concat(a?.Steps.Select(s => s.StepId) ?? Enumerable.Empty<string>()).Distinct();
        foreach (var id in order)
        {
            var (ra, rb) = (a?.Last(id), b.Last(id));
            if (ra == null && rb == null) continue;
            string ta = a == null ? "" : StepText(ra), tb = StepText(rb);
            Rows.Add(new CompareRow("단계", $"{id} {Options.KindText((rb ?? ra)!.Kind)}", ta, tb, a != null && ra?.Outcome != rb?.Outcome ? "경로 다름" : ""));
        }

        var changed = new List<string>();
        foreach (var name in b.Variables.Select(v => v.Variable).Concat(a?.Variables.Select(v => v.Variable) ?? Enumerable.Empty<string>()).Distinct())
        {
            string va = a?.Variables.FirstOrDefault(v => v.Variable == name)?.Value ?? "", vb = b.Variables.FirstOrDefault(v => v.Variable == name)?.Value ?? "";
            string diff = a == null || va == vb ? "" : ScenarioText.TryNumber(va, out var na) && ScenarioText.TryNumber(vb, out var nb) ? Signed(nb - na) : "다름";
            Rows.Add(new CompareRow("변수", name, va, vb, diff));
            if (diff.Length > 0) changed.Add($"{name} {va} → {vb}" + (diff != "다름" ? $" ({diff})" : ""));
        }
        var inputs = b.Inputs.Where(i => a != null && a.Inputs.FirstOrDefault(x => x.Variable == i.Variable)?.Value != i.Value)
            .Select(i => $"{i.Variable} {a!.Inputs.FirstOrDefault(x => x.Variable == i.Variable)?.Value ?? "(없음)"} → {i.Value}").ToList();
        foreach (var i in b.Inputs) Rows.Add(new CompareRow("입력값", i.Variable, a?.Inputs.FirstOrDefault(x => x.Variable == i.Variable)?.Value ?? "", i.Value,
            inputs.Any(x => x.StartsWith(i.Variable + " ")) ? "다름" : ""));

        string Brief(RunRecord r) => r.Outcome == RunOutcome.Passed ? r.Summary : $"{Outcome(r.Outcome)} — {r.Summary}"; // PASS 요약은 "PASS — n단계 실행"
        var text = new StringBuilder($"{b.Id}: {Brief(b)}");
        if (a != null)
        {
            text.Append(a.Outcome == b.Outcome ? $"\n기준 {a.Id}도 {Outcome(a.Outcome)}입니다." : $"\n기준 {a.Id}: {Brief(a)}");
            if (changed.Count > 0) text.Append($"\n값이 다른 변수: {string.Join(", ", changed)}");
            if (inputs.Count > 0) text.Append($"\n입력값 차이: {string.Join(", ", inputs)}");
            if (a.ScenarioVersion != b.ScenarioVersion) text.Append($"\n시나리오 버전이 다릅니다 (v{a.ScenarioVersion} → v{b.ScenarioVersion}).");
        }
        Conclusion = text.ToString();
    }

    static string StepText(StepResult? r) => r == null ? "실행 안 됨" : (r.Kind, r.Outcome) switch
    {
        (StepKind.If, StepOutcome.Passed) => "참",
        (StepKind.If, _) => "거짓",
        (_, StepOutcome.Passed) => "성공",
        (_, StepOutcome.Branched) => "실패 경로",
        (_, StepOutcome.Failed) => "실패",
        _ => "실행 중",
    } + (r.Judgements.Count > 0 ? " · " + string.Join(", ", r.Judgements.Select(j => $"{j.Left}={j.Actual}").Distinct()) : "");

    static string Signed(decimal value) => (value > 0 ? "+" : "") + value.ToString("0.##########", CultureInfo.InvariantCulture);

    static string Outcome(RunOutcome outcome) => outcome switch
    {
        RunOutcome.Passed => "PASS",
        RunOutcome.Failed => "FAIL",
        RunOutcome.Stopped => "중지",
        _ => "실행 중",
    };

    static string Quote(string cell) => cell.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0 ? cell : $"\"{cell.Replace("\"", "\"\"")}\"";
}

/// <summary>비교 표의 한 줄.</summary>
public sealed record CompareRow(string Section, string Item, string Baseline, string Selected, string Diff)
{
    public bool IsDifferent => Diff.Length > 0;
}
