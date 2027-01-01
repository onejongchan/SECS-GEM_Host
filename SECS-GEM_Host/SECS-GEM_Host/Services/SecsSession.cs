using log4net;
using SecsGem;
using SecsGem.Simulation;
using SecsGem.Simulation.Scenarios;
using static SecsGem.Item;

namespace SECS_GEM_Host.Services;

/// <summary>
/// HSMS 연결 하나와 역할. 받은 1차 메시지는 시나리오가 실행 중이면 그 시나리오로, 아니면 기본 회신으로 보낸다:
/// 메시지 화면에서 자동 회신을 켠 설정이 먼저고, 없으면 Host 역할은 표준 회신(E5, E30), Equipment 역할은 가상 장비(VirtualEquipment)가 답한다.
/// </summary>
public sealed class SecsSession
{
    static readonly TimeSpan CommDelay = TimeSpan.FromSeconds(10); // E30 establish-communications retry delay
    static readonly ILog Log = LogManager.GetLogger(typeof(SecsSession));

    readonly ObjectStore _objects = new(); // 장비가 S14F3으로 올린 맵
    volatile VirtualEquipment? _equipment;
    volatile ScenarioRunner? _run;
    volatile IReadOnlyList<MessagePreset> _replies = Array.Empty<MessagePreset>(); // 자동 회신을 켠 설정
    volatile bool _establishing;

    public SecsSession(HsmsConnection connection, ProjectStore store)
    {
        void ReadReplies() => _replies = store.Messages.Where(m => m.AutoReply).ToArray(); // 받는 쪽은 다른 스레드다
        ReadReplies();
        store.MessagesChanged += ReadReplies;
        Connection = connection;
        connection.PrimaryMessageReceived += OnPrimary;
        connection.StateChanged += (_, state) =>
        {
            if (state == HsmsState.Selected && Role == ScenarioRole.Host) _ = EstablishCommunicationAsync();
            Changed?.Invoke();
        };
    }

    public HsmsConnection Connection { get; }

    /// <summary>연결을 시작할 때의 역할.</summary>
    public ScenarioRole Role { get; private set; }

    public bool IsStarted { get; private set; }

    /// <summary>S1F14로 받은 장비의 모델과 소프트웨어 버전. 아직 모르면 빈 글자.</summary>
    public string Equipment { get; private set; } = "";

    /// <summary>지금 실행 중인 것 (예: 시나리오 'GEM 초기화'). 없으면 null. 한 번에 하나만 돈다.</summary>
    public string? Running { get; set; }

    /// <summary>연결 상태나 역할이 바뀌었다 (백그라운드 스레드일 수 있다).</summary>
    public event Action? Changed;

    public void Start(AppSettings settings)
    {
        var options = Connection.Options;
        options.Mode = settings.Mode;
        options.IpAddress = settings.IpAddress.Trim();
        options.Port = settings.Port;
        options.DeviceId = settings.DeviceId;
        (options.T3, options.T5, options.T6) = (TimeSpan.FromSeconds(settings.T3), TimeSpan.FromSeconds(settings.T5), TimeSpan.FromSeconds(settings.T6));
        (options.T7, options.T8, options.LinktestInterval) = (TimeSpan.FromSeconds(settings.T7), TimeSpan.FromSeconds(settings.T8), TimeSpan.FromSeconds(settings.Linktest));
        options.IsEquipment = settings.Role == ScenarioRole.Equipment; // 장비 쪽만 S9 오류 보고
        Role = settings.Role;
        Equipment = "";
        _equipment = Role == ScenarioRole.Equipment ? new VirtualEquipment(Connection) : null;
        Connection.Start();
        IsStarted = true;
        Changed?.Invoke();
    }

    public async Task StopAsync()
    {
        await Connection.StopAsync(); // sends Separate.req
        _equipment?.Dispose();
        _equipment = null;
        IsStarted = false;
        Changed?.Invoke();
    }

    public ScenarioRunner CreateRunner(Scenario scenario, Func<string, MessagePreset?> findMessage) =>
        new(Connection, scenario, findMessage, ReplyAsync);

    /// <summary>끝까지 실행한다. 그동안 받은 1차 메시지는 이 시나리오로 보낸다.</summary>
    public async Task<RunRecord> RunAsync(ScenarioRunner run, IEnumerable<Assignment>? inputs = null, CancellationToken stop = default)
    {
        _run = run;
        try { return await Task.Run(() => run.RunAsync(inputs, stop)); }
        finally { _run = null; }
    }

    /// <summary>이 시나리오를 지금 실행할 수 없는 까닭. 실행할 수 있으면 null.</summary>
    public string? Refuse(Scenario scenario)
    {
        if (Running != null) return $"{Running}을(를) 실행하고 있습니다. 끝나거나 중지한 뒤에 실행하세요.";
        if (!IsStarted) return "연결이 시작되지 않았습니다. 위쪽 [연결]을 누른 뒤 실행하세요.";
        if (scenario.Role != Role) return $"이 시나리오는 {scenario.Role} 역할인데 지금 연결은 {Role} 역할입니다.\n위쪽 역할을 바꾸고 다시 연결하세요.";
        return Connection.State != HsmsState.Selected && SendsFirst(scenario)
            ? "아직 연결되지 않았습니다. 왼쪽 아래 상태가 '연결됨 (SELECTED)'으로 바뀐 뒤 실행하세요.\n\n바뀌지 않으면 상대 프로그램이 켜져 있는지, 환경 설정의 IP와 Port가 맞는지 확인하세요."
            : null;
    }

    // 첫 통신이 송신이면 연결된 뒤에만 시작할 수 있다. 수신 대기나 지연으로 시작하면 그동안 연결될 수 있다
    static bool SendsFirst(Scenario scenario)
    {
        var step = scenario.Steps.FirstOrDefault();
        for (int i = 0; i < scenario.Steps.Count && step is { Kind: StepKind.SetVariable or StepKind.If }; i++) step = scenario.Find(step.Next);
        return step is { Kind: StepKind.Send };
    }

    /// <summary>끊겼으면 다시 연결되어 통신이 확립될 때까지 기다린다. limit이 지나거나 stop이 오면 그대로 돌아온다.</summary>
    public async Task WaitForLinkAsync(TimeSpan limit, CancellationToken stop)
    {
        if (Connection.State == HsmsState.Selected) return;
        var until = DateTime.UtcNow + limit;
        for (bool selected = false; DateTime.UtcNow < until && !stop.IsCancellationRequested; await Task.Delay(200))
        {
            if (selected && !_establishing) return;
            selected = Connection.State == HsmsState.Selected;
        }
    }

    /// <summary>시나리오가 회신하지 않는 메시지의 기본 회신.</summary>
    public async Task ReplyAsync(PrimaryMessageEventArgs e)
    {
        if (e.Message.ReplyExpected && Chosen(e.Message) is { } chosen) await e.ReplyAsync(chosen);
        else if (_equipment is { } equipment)
        {
            if (!await equipment.HandleAsync(e) && e.Message.Stream != 9) await Connection.SendAsync(VirtualEquipment.Refuse(e)); // S9에 S9로 답하면 끝나지 않는다
        }
        else if (e.Message.ReplyExpected) await e.ReplyAsync(Standard(e.Message, _objects));
    }

    // async void 이벤트 처리기: 예외가 밖으로 나가면 프로세스가 죽으니 여기서 로그로 남긴다
    async void OnPrimary(object? sender, PrimaryMessageEventArgs e)
    {
        try
        {
            if (_run is { } run) run.Receive(e);
            else await ReplyAsync(e);
        }
        catch (Exception ex) { Log.Error($"{e.Message.Name} 회신 실패: {ex.Message}"); }
    }

    /// <summary>호스트의 회신: 자동 회신을 켠 설정, 없으면 표준 회신.</summary>
    internal SecsMessage HostReply(SecsMessage m) => Chosen(m) ?? Standard(m, _objects);

    /// <summary>로그의 메시지에 호스트가 할 회신. 로그에 있는 맵이 지금 장비에 줄 맵과 섞이지 않게 따로 둔다.</summary>
    internal Func<SecsMessage, SecsMessage> LogReply()
    {
        var objects = new ObjectStore();
        return m => Chosen(m) ?? Standard(m, objects);
    }

    // 받은 메시지에 자동 회신을 켠 설정. 값의 {1.2}는 받은 메시지의 항목이다
    SecsMessage? Chosen(SecsMessage m)
    {
        if (_replies.FirstOrDefault(p => p.Stream == m.Stream && p.Function == m.Function + 1) is not { } preset) return null;
        try { return preset.Build(new ScenarioValues(m, _ => null, _ => null).Lookup); }
        catch (FormatException ex)
        {
            Log.Warn($"자동 회신 '{preset.Name}'을(를) 만들지 못해 기본 회신을 보냄: {ex.Message}");
            return null;
        }
    }

    // Host replies to equipment-initiated primaries (SEMI E5 / E30, E39 for S14)
    static SecsMessage Standard(SecsMessage m, ObjectStore objects) => objects.Answer(m) ?? (m.Stream, m.Function) switch
    {
        (1, 1) => new(1, 2, false, L()),                                        // host answers with an empty list
        (1, 13) => new(1, 14, false, L(B(0), L())),                            // COMMACK 0
        // shortcut: always the 16-char TIME (yyyyMMddHHmmsscc), send "yyMMddHHmmss" instead if the equipment's TimeFormat EC is 0.
        (2, 17) => new(2, 18, false, A(DateTime.Now.ToString("yyyyMMddHHmmssff"))),
        (2, 25) => new(2, 26, false, m.Item),                                   // loopback diagnostic: echo the data
        (5, 1) => new(5, 2, false, B(0)),                                       // ACKC5 0
        (5, 9) or (5, 11) or (5, 15) => new(5, (byte)(m.Function + 1), false), // exception notify confirms (header only)
        (6, 1) or (6, 3) or (6, 9) or (6, 11) or (6, 13) => new(6, (byte)(m.Function + 1), false, B(0)), // ACKC6 0
        (6, 5) => new(6, 6, false, B(0)),                                       // GRANT6 0: multi-block send permitted
        (7, 1) => new(7, 2, false, B(5)),                                       // PPGNT 5: host stores no process programs
        (7, 3) => new(7, 4, false, B(1)),                                       // ACKC7 1: permission not granted
        (7, 5) => new(7, 6, false, L()),                                        // empty list: process program request denied
        (7, 27) => new(7, 28, false),                                           // header only
        (10, 1) => new(10, 2, false, B(0)),                                     // ACKC10 0: the text is shown in the log
        _ => new(m.Stream, 0, false),                                           // SxF0 abort (E5) for streams the host does not handle
    };

    // E30: repeat S1F13 every CommDelay until the equipment answers COMMACK 0
    async Task EstablishCommunicationAsync()
    {
        if (_establishing) return;
        _establishing = true;
        try
        {
            while (Connection.State == HsmsState.Selected)
            {
                try
                {
                    var reply = await Connection.SendAsync(new SecsMessage(1, 13, true, L()));
                    if (reply?.Item is { Format: SecsFormat.L, Count: > 0 } body
                        && body[0] is { Format: SecsFormat.B or SecsFormat.U1, Count: 1 } commack && commack.GetValue<byte>() == 0)
                    {
                        Log.Info("Communication established (COMMACK 0)");
                        if (body.Count > 1) Equipment = string.Join(" ", ScenarioText.Walk(body[1]).Where(x => x.Item.Format == SecsFormat.A).Select(x => x.Item.GetString().Trim())).Trim();
                        Changed?.Invoke();
                        return;
                    }
                    Log.Warn($"S1F13 not accepted, retrying in {CommDelay.TotalSeconds:0}s");
                }
                catch (Exception ex) { Log.Warn($"S1F13 failed: {ex.Message}"); }
                await Task.Delay(CommDelay);
            }
        }
        finally { _establishing = false; }
    }
}
