using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem;
using SecsGem.Simulation;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>
/// "실행 이력": 지난 실행 목록과 두 실행 비교 (단계 결과, 주고받은 메시지의 다른 항목, 변수, 입력값의 차이).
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

    public string BaselineHeader => Baseline == null ? "기준" : $"기준 {Baseline.Id}";

    public string SelectedHeader => Selected?.Id ?? "";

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

    /// <summary>[CSV로 내보내기]: 고른 실행을 CSV로.</summary>
    [RelayCommand]
    void Export()
    {
        if (Selected is not { } run) return;
        var csv = new CsvFile();
        csv.Line("실행", run.Id);
        csv.Line("시나리오", run.Scenario, $"v{run.ScenarioVersion}");
        csv.Line("역할", Options.RoleText(run.Role));
        csv.Line("시작", run.Started.ToString("yyyy-MM-dd HH:mm:ss.fff"));
        csv.Line("걸린 시간(초)", run.Seconds.ToString("0.000", CultureInfo.InvariantCulture));
        csv.Line("결과", Options.OutcomeText(run.Outcome), run.Summary);
        csv.Line("문제 단계", run.ProblemStep);
        csv.Line();
        csv.Line("단계", "종류", "결과", "설명", "시작", "초");
        foreach (var s in run.Steps) csv.Line(s.StepId, Options.KindText(s.Kind), s.Outcome, s.Detail, s.Started.ToString("HH:mm:ss.fff"), s.Seconds.ToString("0.000", CultureInfo.InvariantCulture));
        csv.Line();
        csv.Line("판정 단계", "조건", "실제값", "비교", "기준값", "결과", "설명");
        foreach (var s in run.Steps)
            foreach (var j in s.Judgements) csv.Line(s.StepId, j.Condition, j.Actual, ScenarioText.Symbol(j.Op), j.Expected, j.Passed ? "참" : "거짓", j.Reason());
        csv.Line();
        csv.Line("시간", "단계", "방향", "메시지", "값", "결과");
        foreach (var e in run.Log) csv.Line(e.Time.ToString("HH:mm:ss.fff"), e.StepId, e.Sent ? "송신" : "수신", e.Message, e.Data, e.Result);
        csv.Line();
        csv.Line("변수", "처음 값", "끝 값");
        foreach (var v in run.Variables) csv.Line(v.Variable, run.Inputs.FirstOrDefault(i => i.Variable == v.Variable)?.Value, v.Value);
        csv.Save(_dialogs, $"{run.Id} {run.Scenario}.csv");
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
        if (Selected == null) Compare(); // 기록이 없다는 안내
    }

    void Compare()
    {
        Rows.Clear();
        OnPropertyChanged(nameof(BaselineHeader));
        OnPropertyChanged(nameof(SelectedHeader));
        if (Selected is not { } b)
        {
            Conclusion = "실행 기록이 없습니다. 시나리오를 실행하면 여기에 남습니다.";
            return;
        }
        var a = Baseline;
        bool judged = a is { Outcome: not RunOutcome.Logged } && b.Outcome != RunOutcome.Logged; // 로그에서 옮긴 기록에는 판정이 없다
        Rows.Add(new CompareRow("결과", "판정", a == null ? "" : Options.OutcomeText(a.Outcome), Options.OutcomeText(b.Outcome), judged && a!.Outcome != b.Outcome ? "다름" : ""));
        Rows.Add(new CompareRow("결과", "걸린 시간", a == null ? "" : Options.Duration(a.Seconds), Options.Duration(b.Seconds), ""));

        // 두 실행 사이에 단계를 넣거나 옮겨 번호가 바뀌었어도 같은 단계끼리 견준다
        static string Key(RunRecord run, string id) => run.Snapshot?.Find(id)?.Key ?? id;
        var (was, now) = (a?.Steps.ToLookup(s => Key(a, s.StepId)), b.Steps.ToLookup(s => Key(b, s.StepId)));
        var order = (b.Snapshot?.Steps.Select(s => s.Key) ?? Enumerable.Empty<string>())
            .Concat(now.Select(g => g.Key)).Concat(was?.Select(g => g.Key) ?? Enumerable.Empty<string>()).Distinct();
        foreach (var key in order)
        {
            var (ra, rb) = (was?[key].LastOrDefault(), now[key].LastOrDefault());
            if (ra == null && rb == null) continue;
            string ta = a == null ? "" : StepText(ra), tb = StepText(rb);
            string? before = ra?.StepId, id = rb?.StepId ?? b.Snapshot?.Steps.Find(s => s.Key == key)?.Id;
            string number = before == null || before == id ? id! : id == null ? $"(기준 {before})" : $"{id} (기준 {before})";
            Rows.Add(new CompareRow("단계", $"{number} {Options.KindText((rb ?? ra)!.Kind)}", ta, tb, a != null && ra?.Outcome != rb?.Outcome ? "경로 다름" : ""));
            foreach (var row in DataRows(a, ra, b, rb)) Rows.Add(row);
        }

        var changed = new List<string>();
        foreach (var name in b.Variables.Select(v => v.Variable).Concat(a?.Variables.Select(v => v.Variable) ?? Enumerable.Empty<string>()).Distinct())
        {
            string va = a?.Variables.FirstOrDefault(v => v.Variable == name)?.Value ?? "없음", vb = b.Variables.FirstOrDefault(v => v.Variable == name)?.Value ?? "없음";
            string diff = a == null || va == vb ? "" : Difference(va, vb);
            Rows.Add(new CompareRow("변수", name, va, vb, diff));
            if (diff.Length > 0) changed.Add($"{name} {va} → {vb}" + (diff != "다름" ? $" ({diff})" : ""));
        }
        foreach (var i in b.Inputs)
        {
            string before = a?.Inputs.FirstOrDefault(x => x.Variable == i.Variable)?.Value ?? "없음";
            Rows.Add(new CompareRow("입력값", i.Variable, before, i.Value, a != null && before != i.Value ? "다름" : ""));
        }
        if (a != null && a.ScenarioVersion != b.ScenarioVersion)
            Rows.Insert(1, new CompareRow("결과", "시나리오 버전", $"v{a.ScenarioVersion}", $"v{b.ScenarioVersion}", "다름"));

        static string Brief(RunRecord r) => $"{r.Id}: {Options.OutcomeText(r.Outcome)}, {Options.Summary(r)}";
        Conclusion = Brief(b) + (a == null ? "" : "\n기준 " + Brief(a)) + (changed.Count == 0 ? "" : $"\n값이 다른 변수: {string.Join(", ", changed)}");
    }

    static string StepText(StepResult? r) => r == null ? "실행 안 됨" : string.Join(", ", r.Judgements.Select(j => j.Value()).Prepend(r.Code).Where(text => text.Length > 0).Distinct()
        .Prepend((r.Kind, r.Outcome) switch
        {
            (StepKind.If, StepOutcome.Passed) => "참",
            (StepKind.If, _) => "거짓",
            (_, StepOutcome.Passed) => "성공",
            (_, StepOutcome.Branched) => "실패 경로",
            (_, StepOutcome.Failed) => "실패",
            _ => "실행 중",
        }));

    // 같은 단계가 두 실행에서 주고받은 메시지의 다른 항목들
    static IEnumerable<CompareRow> DataRows(RunRecord? a, StepResult? ra, RunRecord b, StepResult? rb)
    {
        if (a == null || ra is null or { Message: "" } || rb is null or { Message: "" }) yield break;
        var (before, after) = (SecsMessage.Parse(ra.Message), SecsMessage.Parse(rb.Message));
        if (before.Name != after.Name)
        {
            yield return new CompareRow("데이터", "메시지", before.Name, after.Name, "다름");
            yield break;
        }
        foreach (var (path, x, y) in ScenarioText.Differences(before.Item, after.Item))
        {
            if (SubstrateMap.Find(x) is { } old && SubstrateMap.Find(y) is { } map) // XML을 통째로 견주지 않고 맵의 값과 칸으로 보인다
            {
                foreach (var d in map.Differences(old)) yield return new CompareRow("데이터", $"{after.Name} {{{path}}} 맵 {d.Name}", d.Before, d.After, d.Name == "칸" ? "다름" : Difference(d.Before, d.After));
                continue;
            }
            bool sameFormat = x?.Format == y?.Format;
            string Value(SecsMessage message, Item? item)
            {
                if (item == null) return "없음";
                var text = ReplyCode.Describe(message, path) is { Length: > 0 } code ? code : ScenarioText.ValueText(item);
                if (!sameFormat) text = $"{item.Format} {text}";
                return text.Length > 200 ? text[..199] + "…" : text; // 레시피 본문처럼 긴 것
            }
            var (was, now) = (Value(before, x), Value(after, y));
            var name = ItemName(b, rb.StepId, path) is { Length: > 0 } known ? known : ItemName(a, ra.StepId, path);
            yield return new CompareRow("데이터", $"{after.Name} {{{path}}} {name}".TrimEnd(), was, now, Difference(was, now));
        }
    }

    // 항목의 이름: 송신이면 메시지 설정에 적은 이름, 수신이면 그 값을 담은 변수. 모르면 빈 글자
    static string ItemName(RunRecord run, string stepId, string path)
    {
        if (run.Snapshot?.Find(stepId) is not { } step) return "";
        if (step.Set.Find(s => s.Value == $"{{{path}}}") is { } saved) return saved.Variable;
        var item = step.Kind == StepKind.Send ? run.Messages.Find(m => m.Name == step.Message)?.Body : null;
        if (path != "0")
            foreach (var part in path.Split('.')) item = item?.Items.ElementAtOrDefault(int.Parse(part) - 1);
        return item?.Name ?? "";
    }

    static string Difference(string before, string after)
    {
        if (!ScenarioText.TryNumber(before, out var a) || !ScenarioText.TryNumber(after, out var b)) return "다름";
        return (b > a ? "+" : "") + (b - a).ToString("0.##########", CultureInfo.InvariantCulture);
    }
}

/// <summary>비교 표의 한 줄.</summary>
public sealed record CompareRow(string Section, string Item, string Baseline, string Selected, string Diff)
{
    public bool IsDifferent => Diff.Length > 0;
}
