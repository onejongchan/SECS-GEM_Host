using SecsGem;
using SecsGem.Simulation.Scenarios;

namespace SECS_GEM_Host.ViewModels;

/// <summary>콤보 상자 항목: 값과 화면에 보일 글자.</summary>
public sealed record Option<T>(T Value, string Text);

public static class Options
{
    public static IReadOnlyList<Option<CompareOp>> Ops { get; } =
        Enum.GetValues<CompareOp>().Select(op => new Option<CompareOp>(op, ScenarioText.Symbol(op))).ToArray();

    public static IReadOnlyList<Option<ScenarioRole>> Roles { get; } = new Option<ScenarioRole>[]
    {
        new(ScenarioRole.Host, "Host — 명령 송신 · 이벤트 수신"),
        new(ScenarioRole.Equipment, "Equipment — 명령 회신 · 이벤트 송신 (모의 장비)"),
    };

    public static IReadOnlyList<Option<HsmsMode>> Modes { get; } = new Option<HsmsMode>[]
    {
        new(HsmsMode.Active, "Active — 상대에게 접속"),
        new(HsmsMode.Passive, "Passive — 접속을 기다림"),
    };

    public static IReadOnlyList<Option<EndResult>> Results { get; } = new Option<EndResult>[]
    {
        new(EndResult.Pass, "PASS — 성공으로 끝냄"),
        new(EndResult.Fail, "FAIL — 실패로 끝냄"),
    };

    public static IReadOnlyList<SecsFormat> Formats { get; } = Enum.GetValues<SecsFormat>();

    public static string KindText(StepKind kind) => kind switch
    {
        StepKind.Send => "메시지 송신",
        StepKind.Wait => "수신 대기",
        StepKind.If => "IF 조건",
        StepKind.Delay => "지연",
        StepKind.SetVariable => "변수 설정",
        _ => "종료",
    };

    public static string RoleText(ScenarioRole role) => role == ScenarioRole.Host ? "Host" : "Equipment";

    /// <summary>걸린 시간: 1초 밑은 ms로 (같은 PC끼리는 몇 ms라 0.0초로 보이지 않게).</summary>
    public static string Duration(double seconds) => seconds < 1 ? $"{seconds * 1000:0.#} ms" : $"{seconds:0.00}초";
}
