using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host.Services;

/// <summary>연속 실행 결과의 보고서: 인쇄하거나 PDF로 저장할 수 있는 HTML 파일 하나.</summary>
public static class SuiteReport
{
    const int MaxDetails = 50; // 자세히 적는 문제 수

    /// <summary>저장할 곳을 물어보고 쓴 뒤, 원하면 연다.</summary>
    public static void Save(IDialogs dialogs, SuiteRecord record, ProjectStore store)
    {
        var name = string.Join("_", $"{record.Started:yyyyMMdd} {record.Suite} {record.Id}.html".Split(Path.GetInvalidFileNameChars()));
        if (dialogs.SaveFile(name, "HTML (*.html)|*.html") is not { } file) return;
        try { File.WriteAllText(file, Html(record, store.Name, id => store.Runs.FirstOrDefault(run => run.Id == id)), Encoding.UTF8); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            dialogs.Info($"저장하지 못했습니다: {ex.Message}");
            return;
        }
        if (dialogs.Confirm($"저장했습니다: {file}\n\n지금 열어 볼까요?")) Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
    }

    /// <param name="findRun">실행 이력을 번호(RUN-###)로 찾는다. 없으면 요약만 적는다.</param>
    public static string Html(SuiteRecord record, string project, Func<string, RunRecord?> findRun)
    {
        var html = new StringBuilder();
        void Line(string text) => html.Append(text).Append('\n');
        void Head(params string[] cells) => Line($"<tr>{string.Concat(cells.Select(c => $"<th>{Text(c)}</th>"))}</tr>");
        void Row(params string?[] cells) => Line($"<tr>{string.Concat(cells.Select(c => $"<td>{Text(c)}</td>"))}</tr>");
        void Info(string label, string value) => Line($"<tr><th>{Text(label)}</th><td>{Text(value)}</td></tr>");

        Line($$"""
            <!DOCTYPE html>
            <html lang="ko"><head><meta charset="utf-8"><title>{{Text($"{record.Suite} {record.Id}")}}</title>
            <style>
            body { font: 12px/1.5 "Malgun Gothic", sans-serif; color: #000; max-width: 960px; margin: 24px auto; padding: 0 16px }
            h1 { font-size: 18px; margin: 0 0 10px } h2 { font-size: 14px; margin: 22px 0 6px } h3 { font-size: 12px; margin: 16px 0 4px }
            table { border-collapse: collapse; width: 100%; margin: 0 0 6px } th, td { border: 1px solid #999; padding: 3px 6px; text-align: left; vertical-align: top; word-break: keep-all }
            .results td:nth-child(n+4):nth-child(-n+6), .results td:nth-child(8), .log td:nth-child(-n+4) { white-space: nowrap }
            .results td:nth-child(7), .judgements td, .log td:nth-child(5) { word-break: normal; overflow-wrap: anywhere }
            th { background: #eee; white-space: nowrap } .info th { width: 110px }
            .Passed { color: #107c10; font-weight: bold } .Failed { color: #c50f1f; font-weight: bold } .Stopped { font-weight: bold }
            pre { font: 11px/1.4 Consolas, "Malgun Gothic", monospace; border: 1px solid #999; padding: 6px; margin: 0 0 6px; white-space: pre-wrap; word-break: break-all }
            @page { size: A4; margin: 14mm } @media print { body { margin: 0; padding: 0; max-width: none } tr, h3 { break-inside: avoid } h2, h3 { break-after: avoid } }
            </style></head><body>
            <h1>SECS/GEM 시험 결과</h1>
            <table class="info">
            """);
        Info("프로젝트", project);
        Info("시험", record.Suite);
        Info("결과 번호", record.Id);
        Info("시작", $"{record.Started:yyyy-MM-dd HH:mm:ss}, {Options.Duration(record.Seconds)}");
        Info("장비", record.Equipment.Length > 0 ? record.Equipment : "모름");
        Info("연결", $"{Options.RoleText(record.Role)}, {record.Link}");
        Line($"<tr><th>결과</th><td>{Outcome(record.Outcome)}, {Text(record.Summary)}</td></tr></table>");

        Line("<h2>시나리오별 결과</h2><table class=\"results\">");
        Head("번호", "회", "시나리오", "결과", "시간", "문제 단계", "내용", "실행 이력");
        for (int i = 0; i < record.Results.Count; i++)
        {
            var r = record.Results[i];
            Line($"<tr><td>{i + 1}</td><td>{r.Round}</td><td>{Text(r.Scenario)}</td><td>{Outcome(r.Outcome)}</td><td>{Text(Options.Duration(r.Seconds))}</td><td>{Text(r.ProblemStep)}</td>"
                 + $"<td>{(r.Outcome == RunOutcome.Passed ? "" : Text(r.Summary))}</td><td>{Text(r.Run)}</td></tr>");
        }
        Line("</table>");

        var problems = record.Results.Select((result, i) => (Number: i + 1, Result: result)).Where(x => x.Result.Outcome != RunOutcome.Passed).ToList();
        if (problems.Count > 0) Line($"<h2>문제{(problems.Count > MaxDetails ? $" (처음 {MaxDetails}개)" : "")}</h2>");
        foreach (var (number, result) in problems.Take(MaxDetails))
        {
            Line($"<h3>{number}. {Text(result.Scenario)}</h3><p>{Text(result.Summary)}</p>");
            if (findRun(result.Run) is not { } run) continue;
            if (run.ProblemStep is { } id && run.Last(id) is { } step)
            {
                if (step.Judgements.Count > 0)
                {
                    Line("<table class=\"judgements\">");
                    Head("조건", "실제값", "비교", "기준값", "결과", "설명");
                    foreach (var j in step.Judgements) Row(j.Condition, j.Actual, ScenarioText.Symbol(j.Op), j.Expected, j.Passed ? "참" : "거짓", j.Reason());
                    Line("</table>");
                }
                if (step.Message.Length > 0) Line($"<pre>{Text(step.Message)}</pre>");
            }
            if (run.Log.Count == 0) continue;
            Line("<table class=\"log\">");
            Head("시간", "단계", "방향", "메시지", "값", "결과");
            foreach (var e in run.Log) Row(e.Time.ToString("HH:mm:ss.fff"), e.StepId, e.Sent ? "송신" : "수신", e.Message, e.Data, e.Result);
            Line("</table>");
        }
        Line("</body></html>");
        return html.ToString();

        static string Outcome(RunOutcome outcome) => $"<span class=\"{outcome}\">{Options.OutcomeText(outcome)}</span>";
    }

    static string Text(string? text) => WebUtility.HtmlEncode(text ?? "");
}
