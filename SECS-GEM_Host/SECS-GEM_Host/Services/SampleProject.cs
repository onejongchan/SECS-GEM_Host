using SecsGem;
using SecsGem.Simulation;
using SecsGem.Simulation.Lots;
using SecsGem.Simulation.Scenarios;
using static SecsGem.SecsFormat;

namespace SECS_GEM_Host.Services;

/// <summary>
/// 새 프로젝트에 넣는 예제: 메시지 설정과 시나리오. 가상 장비(SecsGem.Simulator의 장비 역할, 또는 이 앱의 Equipment 역할)에 바로 돌려 볼 수 있다.
/// 경로 {3.1.2.3}은 S6F11 본문 &lt;L DATAID CEID &lt;L &lt;L RPTID &lt;L V1 V2 V3&gt;&gt;&gt;&gt;의 V3다.
/// </summary>
public static class SampleProject
{
    /// <summary>없는 이름만 더한다 (고친 예제는 그대로 둔다).</summary>
    public static int AddTo(ProjectStore store) => AddGemCheck(store) + Add(store, Messages(), Scenarios()) + AddLines(store) + AddJobs(store);

    /// <summary>GEM 기본 점검: 연속 실행 하나와 그 시나리오, 메시지.</summary>
    public static int AddGemCheck(ProjectStore store)
    {
        int added = Add(store, GemCheck.Messages(), GemCheck.Scenarios());
        if (store.FindSuite(GemCheck.Name) != null) return added;
        store.SaveSuite(GemCheck.Suite());
        return added + 1;
    }

    static int Add(ProjectStore store, IEnumerable<MessagePreset> messages, IEnumerable<Scenario> scenarios)
    {
        int added = 0;
        foreach (var preset in messages.Where(p => store.FindMessage(p.Name) == null))
        {
            store.SaveMessage(preset);
            added++;
        }
        foreach (var scenario in scenarios.Where(s => store.FindScenario(s.Name) == null))
        {
            store.SaveScenario(scenario);
            added++;
        }
        return added;
    }

    /// <summary>장비 구성: 두 장비(SAW, VISION)를 지나는 것과 장비가 하나인 것.</summary>
    public static int AddLines(ProjectStore store)
    {
        var missing = new[] { LineTemplates.SawVision(), LineTemplates.Single() }.Where(line => store.FindLine(line.Name) == null).ToList();
        foreach (var line in missing) store.SaveLine(line);
        return missing.Count;
    }

    /// <summary>Lot이 둘인 Job: SECS-GEM_Client의 가상 장비에 MAG-001과 MAG-002를 넣으면 두 Lot이 겹쳐 돈다.</summary>
    public static int AddJobs(ProjectStore store)
    {
        const string name = "JOB-001";
        if (store.FindJob(name) != null) return 0;
        store.SaveJob(new Job
        {
            Name = name,
            Line = LineTemplates.SawVision().Name,
            Map = string.Join("\n", Enumerable.Repeat("111111111111", 6)),
            Lots = new[] { "001", "002" }.Select(no => new Lot
            {
                LotId = $"LOT-{no}",
                MagazineId = $"MAG-{no}",
                StripIds = Enumerable.Range(1, 5).Select(i => $"LOT-{no}-{i:00}").ToList(),
            }).ToList(),
        });
        return 1;
    }

    static IEnumerable<MessagePreset> Messages()
    {
        yield return Preset("S2F33 리포트 모두 삭제", "리포트 목록을 비워 보내면 정의된 리포트와 이벤트 연결을 모두 지운다.", 2, 33, true,
            List("", Val(U4, "DATAID", "1"), List("리포트 목록 (비우면 전부 삭제)")));
        yield return Preset("S2F33 리포트 1 정의", "RPTID 1 = 공정 상태(SV 3), 레시피(SV 4), 챔버 온도(SV 8).", 2, 33, true,
            List("", Val(U4, "DATAID", "2"), List("리포트 목록",
                List("리포트", Val(U4, "RPTID", "1"), List("VID 목록", Val(U4, "VID ProcessState", "3"), Val(U4, "VID PPExecName", "4"), Val(U4, "VID ChamberTemperature", "8"))))));
        yield return Preset("S2F35 이벤트 310, 315에 리포트 1 연결", "공정 시작(310)과 완료(315) 이벤트에 리포트 1을 붙인다.", 2, 35, true,
            List("", Val(U4, "DATAID", "3"), List("연결 목록",
                List("", Val(U4, "CEID ProcessStarted", "310"), List("RPTID 목록", Val(U4, "RPTID", "1"))),
                List("", Val(U4, "CEID ProcessCompleted", "315"), List("RPTID 목록", Val(U4, "RPTID", "1"))))));
        yield return Preset("S2F37 모든 이벤트 보고 켜기", "CEID 목록을 비우면 모든 이벤트.", 2, 37, true,
            List("", Val(SecsFormat.Boolean, "CEED", "T"), List("CEID 목록 (비우면 전부)")));
        yield return Preset("S2F15 온도 설정값", "EC 202 TemperatureSetpoint를 변수 {Setpoint}로 바꾼다.", 2, 15, true,
            List("", List("", Val(U4, "ECID TemperatureSetpoint", "202"), Val(F4, "ECV", "{Setpoint}", "℃"))));
        yield return Preset("S2F41 START / 기본", "공정 시작 명령. LOTID는 {LotId}, PPID는 {PpId} 변수로 채운다.", 2, 41, true,
            List("", Val(A, "RCMD", "START"), List("파라미터",
                List("", Val(A, "CPNAME", "LOTID"), Val(A, "CPVAL", "{LotId}")),
                List("", Val(A, "CPNAME", "PPID"), Val(A, "CPVAL", "{PpId}")))));
        yield return Preset("S6F12 이벤트 확인", "S6F11에 ACKC6 0으로 회신.", 6, 12, false, Val(B, "ACKC6", "0"));
        yield return Preset("S7F1 레시피 전송 문의", "PPGNT 0 = 보내도 됨, 1 = 이미 있음.", 7, 1, true,
            List("", Val(A, "PPID", "{PpId}"), Val(U4, "LENGTH", "4", "byte")));
        yield return Preset("S7F3 레시피 전송", "레시피 본문(PPBODY)은 바이너리. 받으면 가상 장비가 이벤트 321을 보낸다.", 7, 3, true,
            List("", Val(A, "PPID", "{PpId}"), Val(B, "PPBODY", "0x01 0x02 0x03 0x04")));
        yield return Preset("S2F42 명령 수락", "장비 역할: S2F41에 HCACK 0 (완료)으로 회신.", 2, 42, false,
            List("", Val(B, "HCACK", "0"), List("파라미터 오류 목록")));
        foreach (var (name, kerf) in new[] { ("Z1 정상", "0.046"), ("Z1 상한 초과", "0.053") })
            yield return Preset($"S6F11 Kerf Check End / {name}", $"장비 역할: Kerf 검사 끝 이벤트 (CEID 8, RPTID 101). Kerf 폭 {kerf} mm.", 6, 11, true,
                List("", Val(U4, "DATAID", "21"), Val(U4, "CEID", "8"), List("리포트 목록",
                    List("", Val(U4, "RPTID", "101"), List("값 목록", Val(U1, "V[1] 채널", "1"), Val(A, "V[2] 블레이드 축", "Z1"), Val(F8, "V[3] Kerf 폭", kerf, "mm"))))));
        yield return Preset("S14F2 맵 보내기", "장비의 맵 요청(S14F1)에 회신. OBJID와 맵의 ID는 장비가 물은 Strip ID({3.1})로 채운다. 자동 회신을 켜면 시나리오 없이도 이 맵으로 답한다.", 14, 2, false,
            List("", List("오브젝트 목록", List("", Val(A, "OBJID (Strip ID)", "{3.1}"), Map("{3.1}", bad: 3))), List("결과", Val(U1, "OBJACK", "0"), List("오류 목록"))));
        yield return Preset("S14F2 없는 맵", "맵 요청에 OBJACK 1로 회신. 장비가 맵 없이 어떻게 하는지 볼 때 쓴다.", 14, 2, false,
            List("", List("오브젝트 목록"), List("결과", Val(U1, "OBJACK", "1"), List("오류 목록", List("", Val(U4, "ERRCODE", "3"), Val(A, "ERRTEXT", "Unknown StripMap {3.1}"))))));
        yield return Preset("S14F4 맵 받음", "장비가 올린 맵(S14F3)에 OBJACK 0으로 회신.", 14, 4, false,
            List("", List("오브젝트 목록", List("", Val(A, "OBJID (Strip ID)", "{3.1}"), List("속성 목록"))), List("결과", Val(U1, "OBJACK", "0"), List("오류 목록"))));
        yield return Preset("S14F1 맵 요청", "장비 역할: Strip {StripId}의 맵을 묻는다.", 14, 1, true,
            List("", Val(A, "OBJSPEC", ""), Val(A, "OBJTYPE", "StripMap"), List("OBJID 목록", Val(A, "OBJID (Strip ID)", "{StripId}")),
                List("찾는 조건", List("", Val(A, "ATTRID", "SubstrateType"), Val(A, "ATTRDATA", "Strip"), Val(U1, "ATTRRELN", "0"))), List("ATTRID 목록", Val(A, "ATTRID", "MapData"))));
        yield return Preset("S14F3 결과 맵 올리기", "장비 역할: 작업을 마친 Strip {StripId}의 맵을 올린다.", 14, 3, true,
            List("", Val(A, "OBJSPEC", ""), Val(A, "OBJTYPE", "StripMap"), List("OBJID 목록", Val(A, "OBJID (Strip ID)", "{StripId}")), Map("{StripId}", bad: 5)));
    }

    // 맵 하나를 실은 속성 목록. bad는 불량으로 둘 칸 수
    static PresetItem Map(string id, int bad)
    {
        var map = SubstrateMap.Create(MapFormat.E142, "Integer2", "Strip", id, 5, 20);
        map.Fill(1, 4, 1, 3 + bad, "0002");
        return List("속성 목록", List("", Val(A, "ATTRID", "MapData"), Val(A, "ATTRDATA (맵 XML)", map.ToString())));
    }

    static IEnumerable<Scenario> Scenarios()
    {
        yield return new Scenario
        {
            Name = "GEM 초기화",
            Description = "통신 확립, 리포트 정의, 이벤트 연결, 보고 켜기, ONLINE 전환. 다른 시나리오보다 먼저 한 번 실행한다.",
            Steps =
            {
                Send("01", "S1F13 통신 확립 요청", "02", "통신 확립 요청"),
                Wait("02", "S1F14", "03", "14", "COMMACK 0 확인", Cond("{1}", CompareOp.Equal, "0")),
                Send("03", "S2F33 리포트 모두 삭제", "04"),
                Wait("04", "S2F34", "05", "14", "DRACK 0 확인", Cond("{0}", CompareOp.Equal, "0")),
                Send("05", "S2F33 리포트 1 정의", "06"),
                Wait("06", "S2F34", "07", "14", "DRACK 0 확인", Cond("{0}", CompareOp.Equal, "0")),
                Send("07", "S2F35 이벤트 310, 315에 리포트 1 연결", "08"),
                Wait("08", "S2F36", "09", "14", "LRACK 0 확인", Cond("{0}", CompareOp.Equal, "0")),
                Send("09", "S2F37 모든 이벤트 보고 켜기", "10"),
                Wait("10", "S2F38", "11", "14", "ERACK 0 확인", Cond("{0}", CompareOp.Equal, "0")),
                Send("11", "S1F17 온라인 요청", "12"),
                Wait("12", "S1F18", "13", "14", "ONLACK 0 또는 2", Cond("{0}", CompareOp.Equal, "0"), Cond("{0}", CompareOp.Equal, "2")).Or(),
                End("13", EndResult.Pass, "초기화 완료"),
                End("14", EndResult.Fail, "장비가 거절함"),
            },
        };
        yield return new Scenario
        {
            Name = "공정 시작 확인",
            Description = "온도 설정값을 바꾸고 START. 공정 시작 이벤트(310)의 챔버 온도가 범위 안인지 IF로 판정한다. 먼저 [GEM 초기화]를 실행하세요. Setpoint를 30으로 바꾸면 FAIL.",
            Variables = { Var("Setpoint", "25"), Var("LotId", "LOT_01"), Var("PpId", "PP001"), Var("TempMin", "24"), Var("TempMax", "26") },
            Steps =
            {
                Send("01", "S2F15 온도 설정값", "02", "온도 설정값 보내기"),
                Wait("02", "S2F16", "03", "08", "EAC 0 확인", Cond("{0}", CompareOp.Equal, "0")),
                Send("03", "S2F41 START / 기본", "04", "공정 시작 명령"),
                Wait("04", "S2F42", "05", "08", "HCACK 0 또는 4", Cond("{1}", CompareOp.Equal, "0"), Cond("{1}", CompareOp.Equal, "4")).Or(),
                Wait("05", "S6F11", "06", "09", "공정 시작 이벤트 310", Cond("{2}", CompareOp.Equal, "310")).Timeout(10).Capture(Var("Temp", "{3.1.2.3}"), Var("ProcessState", "{3.1.2.1}")),
                If("06", "07", "10", "챔버 온도가 범위 안인가?", Cond("{Temp}", CompareOp.GreaterOrEqual, "{TempMin}"), Cond("{Temp}", CompareOp.LessOrEqual, "{TempMax}")),
                End("07", EndResult.Pass, "온도 정상"),
                End("08", EndResult.Fail, "응답 오류 (거절, T3 초과)"),
                End("09", EndResult.Fail, "이벤트 미수신 (리포트 연결 확인)"),
                End("10", EndResult.Fail, "온도 범위 벗어남"),
            },
        };
        yield return new Scenario
        {
            Name = "레시피 전송",
            Description = "S7F1으로 문의하고 S7F3으로 레시피를 보낸 뒤 레시피 변경 이벤트(321)를 확인한다.",
            Variables = { Var("PpId", "SAW_NEW") },
            Steps =
            {
                Send("01", "S7F1 레시피 전송 문의", "02"),
                Wait("02", "S7F2", "03", "08", "PPGNT 0 또는 1", Cond("{0}", CompareOp.Equal, "0"), Cond("{0}", CompareOp.Equal, "1")).Or(),
                Send("03", "S7F3 레시피 전송", "04"),
                Wait("04", "S7F4", "05", "08", "ACKC7 0 확인", Cond("{0}", CompareOp.Equal, "0")),
                Wait("05", "S6F11", "06", "08", "레시피 변경 이벤트 321", Cond("{2}", CompareOp.Equal, "321")).Timeout(10),
                Send("06", "S6F12 이벤트 확인", "07"),
                End("07", EndResult.Pass, "전송 완료"),
                End("08", EndResult.Fail, "전송 실패"),
            },
        };
        yield return new Scenario
        {
            Name = "Kerf Check End",
            Description = "START 명령 뒤 Kerf 검사 이벤트(CEID 8)의 Kerf 폭이 허용 범위인지 판정한다. 장비 역할의 [장비 모의 응답 / Kerf Check End]와 짝.",
            Variables = { Var("LotId", "LOT_01"), Var("PpId", "SAW_01"), Var("KerfMin", "0.040"), Var("KerfMax", "0.050") },
            Steps =
            {
                Send("01", "S2F41 START / 기본", "02", "START 명령"),
                Wait("02", "S2F42", "03", "07", "HCACK 0 확인", Cond("{1}", CompareOp.Equal, "0")),
                Wait("03", "S6F11", "04", "08", "Kerf 검사 이벤트 (CEID 8)", Cond("{2}", CompareOp.Equal, "8")).Timeout(10).Capture(Var("KerfWidth", "{3.1.2.3}")),
                Send("04", "S6F12 이벤트 확인", "05", "ACKC6 0 회신"),
                If("05", "06", "09", "Kerf 폭이 범위 안인가? (mm)", Cond("{KerfWidth}", CompareOp.GreaterOrEqual, "{KerfMin}"), Cond("{KerfWidth}", CompareOp.LessOrEqual, "{KerfMax}")),
                End("06", EndResult.Pass, "Kerf 정상"),
                End("07", EndResult.Fail, "응답 오류 (T3 초과, 거부)"),
                End("08", EndResult.Fail, "이벤트 미수신 (10초)"),
                End("09", EndResult.Fail, "Kerf 범위 초과"),
            },
        };
        yield return new Scenario
        {
            Name = "장비 모의 응답 / Kerf Check End",
            Role = ScenarioRole.Equipment,
            Description = "장비 역할: 호스트의 START에 HCACK 0으로 회신하고 Kerf 검사 이벤트를 보낸다. 보낼 S6F11을 [Z1 정상]으로 바꾸면 호스트 쪽이 PASS.",
            Steps =
            {
                Wait("01", "S2F41", "02", "06", "호스트의 START 명령", Cond("{1}", CompareOp.Equal, "START")),
                Send("02", "S2F42 명령 수락", "03", "HCACK 0 회신"),
                Send("03", "S6F11 Kerf Check End / Z1 상한 초과", "04", "Kerf 검사 결과 보고"),
                Wait("04", "S6F12", "05", "06", "ACKC6 0 확인", Cond("{0}", CompareOp.Equal, "0")),
                End("05", EndResult.Pass, "모의 응답 완료"),
                End("06", EndResult.Fail, "호스트 응답 이상"),
            },
        };
        yield return new Scenario
        {
            Name = "스트립 맵",
            Description = "장비가 S14F1로 물은 Strip의 맵을 S14F2로 보내고, 작업한 뒤 S14F3으로 올린 결과 맵의 크기를 확인한다. 장비 역할의 [장비 모의 응답 / 스트립 맵]과 짝. 맵은 메시지 화면의 [S14F2 맵 보내기]에서 고친다.",
            Steps =
            {
                Wait("01", "S14F1", "02", "07", "장비의 맵 요청", Cond("{2}", CompareOp.Equal, "StripMap")).Timeout(60).Capture(Var("StripId", "{3.1}")),
                Send("02", "S14F2 맵 보내기", "03", "맵 보내기"),
                Wait("03", "S14F3", "04", "08", "장비가 올린 결과 맵", Cond("{2}", CompareOp.Equal, "StripMap"), Cond("{3.1}", CompareOp.Equal, "{StripId}")).Timeout(60).Capture(Var("Good", "{4.1.2.Good}")),
                Send("04", "S14F4 맵 받음", "05", "OBJACK 0 회신"),
                If("05", "06", "09", "결과 맵의 크기가 보낸 맵과 같은가?", Cond("{03:4.1.2.Rows}", CompareOp.Equal, "{02:1.1.2.1.2.Rows}"), Cond("{03:4.1.2.Columns}", CompareOp.Equal, "{02:1.1.2.1.2.Columns}")),
                End("06", EndResult.Pass, "맵을 주고받음"),
                End("07", EndResult.Fail, "맵 요청이 오지 않음 (60초)"),
                End("08", EndResult.Fail, "결과 맵이 오지 않음 (60초)"),
                End("09", EndResult.Fail, "결과 맵의 크기가 다름"),
            },
        };
        yield return new Scenario
        {
            Name = "장비 모의 응답 / 스트립 맵",
            Role = ScenarioRole.Equipment,
            Description = "장비 역할: S14F1로 맵을 묻고, 받은 맵의 ID와 양품 수를 확인한 뒤 S14F3으로 결과 맵을 올린다.",
            Variables = { Var("StripId", "STRIP-000001") },
            Steps =
            {
                Send("01", "S14F1 맵 요청", "02", "맵 요청"),
                Wait("02", "S14F2", "03", "06", "OBJACK 0과 맵의 ID 확인", Cond("{2.1}", CompareOp.Equal, "0"), Cond("{1.1.2.1.2.Id}", CompareOp.Equal, "{StripId}")).Capture(Var("Good", "{1.1.2.1.2.Good}")),
                Send("03", "S14F3 결과 맵 올리기", "04", "결과 맵 올리기"),
                Wait("04", "S14F4", "05", "07", "OBJACK 0 확인", Cond("{2.1}", CompareOp.Equal, "0")),
                End("05", EndResult.Pass, "맵을 주고받음"),
                End("06", EndResult.Fail, "맵을 받지 못함"),
                End("07", EndResult.Fail, "결과 맵을 받지 않음"),
            },
        };
    }

    static MessagePreset Preset(string name, string description, byte stream, byte function, bool wait, PresetItem? body) => new()
    {
        Name = name, Description = description, Stream = stream, Function = function, Wait = wait, Body = body,
    };

    static PresetItem List(string name, params PresetItem[] items) => new() { Name = name, Format = L, Items = items.ToList() };

    static PresetItem Val(SecsFormat format, string name, string value, string unit = "") => new() { Name = name, Format = format, Value = value, Unit = unit };

    static ScenarioStep Send(string id, string message, string? next, string title = "") =>
        new() { Id = id, Kind = StepKind.Send, Message = message, Next = next, Title = title };

    static ScenarioStep Wait(string id, string expect, string? next, string? @else, string title, params Condition[] conditions) =>
        new() { Id = id, Kind = StepKind.Wait, Expect = expect, Next = next, Else = @else, Title = title, Conditions = conditions.ToList() };

    static ScenarioStep If(string id, string next, string @else, string title, params Condition[] conditions) =>
        new() { Id = id, Kind = StepKind.If, Next = next, Else = @else, Title = title, Conditions = conditions.ToList() };

    static ScenarioStep End(string id, EndResult result, string title) => new() { Id = id, Kind = StepKind.End, Result = result, Title = title };

    static Condition Cond(string left, CompareOp op, string right) => new() { Left = left, Op = op, Right = right };

    static Assignment Var(string name, string value) => new() { Variable = name, Value = value };

    static ScenarioStep Or(this ScenarioStep step)
    {
        step.Any = true;
        return step;
    }

    static ScenarioStep Timeout(this ScenarioStep step, double seconds)
    {
        step.Timeout = seconds;
        return step;
    }

    static ScenarioStep Capture(this ScenarioStep step, params Assignment[] values)
    {
        step.Set = values.ToList();
        return step;
    }
}
