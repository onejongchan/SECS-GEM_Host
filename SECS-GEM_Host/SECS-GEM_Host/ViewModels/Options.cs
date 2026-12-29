using SecsGem;
using SecsGem.Simulation.Lots;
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
        new(ScenarioRole.Host, "Host"),
        new(ScenarioRole.Equipment, "Equipment (모의 장비)"),
    };

    public static IReadOnlyList<Option<HsmsMode>> Modes { get; } = new Option<HsmsMode>[]
    {
        new(HsmsMode.Active, "Active (상대에게 접속)"),
        new(HsmsMode.Passive, "Passive (접속을 기다림)"),
    };

    public static IReadOnlyList<Option<EndResult>> Results { get; } = new Option<EndResult>[]
    {
        new(EndResult.Pass, "PASS"),
        new(EndResult.Fail, "FAIL"),
    };

    public static IReadOnlyList<SecsFormat> Formats { get; } = Enum.GetValues<SecsFormat>();

    /// <summary>장비가 쓰는 DATAID, RPTID, VID, CEID의 형식 (E5).</summary>
    public static IReadOnlyList<SecsFormat> IdFormats { get; } = new[]
    {
        SecsFormat.U4, SecsFormat.U2, SecsFormat.U1, SecsFormat.U8, SecsFormat.I4, SecsFormat.I2, SecsFormat.I1, SecsFormat.I8, SecsFormat.A,
    };

    /// <summary>장비 구성의 단계를 주고받는 메시지.</summary>
    public static IReadOnlyList<Option<StepMessage>> StepMessages { get; } = new Option<StepMessage>[]
    {
        new(StepMessage.Event, "S6F11 이벤트"),
        new(StepMessage.Command, "S2F41 명령"),
        new(StepMessage.MapDownload, "S12F15 Map 받아 감"),
        new(StepMessage.MapUpload, "S12F9 Map 올림"),
    };

    public static IReadOnlyList<Option<HostFault>> HostFaults { get; } = new Option<HostFault>[]
    {
        new(HostFault.None, "없음"),
        new(HostFault.NoReply, "이벤트에 회신하지 않음 (T3)"),
        new(HostFault.NoMap, "Map 요청에 Map 없음으로 답함"),
        new(HostFault.MapBusy, "Map 전송 문의를 거절 (GRNT1 1)"),
        new(HostFault.MapRejected, "올린 Map을 거절 (MDACK 1)"),
        new(HostFault.WrongStripCount, "STRIP_COUNT를 하나 많게 보냄"),
    };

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

    /// <summary>실행 요약. PASS면 단계 수만 쓴다 (결과는 옆에 따로 나온다).</summary>
    public static string Summary(RunRecord run) => run.Outcome == RunOutcome.Passed ? $"{run.Steps.Count}단계 실행" : run.Summary;

    public static string LotStateText(LotState state) => state switch
    {
        LotState.Waiting => "대기",
        LotState.Registering => "등록 중",
        LotState.Registered => "등록됨",
        LotState.Running => "진행 중",
        LotState.Held => "보류",
        _ => "완료",
    };

    public static string OutcomeText(RunOutcome outcome) => outcome switch
    {
        RunOutcome.Passed => "PASS",
        RunOutcome.Failed => "FAIL",
        RunOutcome.Stopped => "중지",
        RunOutcome.Logged => "로그",
        _ => "실행 중",
    };

    /// <summary>걸린 시간: 1초 밑은 ms로 (같은 PC끼리는 몇 ms라 0.0초로 보이지 않게).</summary>
    public static string Duration(double seconds) => seconds < 1 ? $"{seconds * 1000:0.#} ms" : $"{seconds:0.00}초";
}
