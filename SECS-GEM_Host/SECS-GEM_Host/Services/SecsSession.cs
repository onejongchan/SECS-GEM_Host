using log4net;
using SecsGem;
using SecsGem.Simulation;
using SecsGem.Simulation.Scenarios;
using static SecsGem.Item;

namespace SECS_GEM_Host.Services;

/// <summary>
/// HSMS 연결 하나와 역할. 받은 1차 메시지는 시나리오가 실행 중이면 그 시나리오로, 아니면 기본 회신으로 보낸다:
/// Host 역할은 표준 회신(E5·E30), Equipment 역할은 가상 장비(SecsGem.Simulation.VirtualEquipment)가 답한다.
/// </summary>
public sealed class SecsSession
{
    static readonly TimeSpan CommDelay = TimeSpan.FromSeconds(10); // E30 establish-communications retry delay
    static readonly ILog Log = LogManager.GetLogger(typeof(SecsSession));

    volatile VirtualEquipment? _equipment;
    volatile ScenarioRunner? _run;
    bool _establishing;

    public SecsSession(HsmsConnection connection)
    {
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

    /// <summary>연결 상태나 역할이 바뀌었다 (백그라운드 스레드일 수 있다).</summary>
    public event Action? Changed;

    public void Start(AppSettings settings)
    {
        var options = Connection.Options;
        options.Mode = settings.Mode;
        options.IpAddress = settings.IpAddress.Trim();
        options.Port = settings.Port;
        options.DeviceId = settings.DeviceId;
        options.T3 = TimeSpan.FromSeconds(settings.T3);
        options.IsEquipment = settings.Role == ScenarioRole.Equipment; // 장비 쪽만 S9 오류 보고
        Role = settings.Role;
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

    /// <summary>실행하는 동안 받은 1차 메시지를 이 시나리오로 보낸다. null이면 다시 기본 회신.</summary>
    public void Attach(ScenarioRunner? run) => _run = run;

    /// <summary>시나리오가 회신하지 않는 메시지의 기본 회신.</summary>
    public async Task ReplyAsync(PrimaryMessageEventArgs e)
    {
        if (_equipment is { } equipment && await equipment.HandleAsync(e)) return;
        if (e.Message.ReplyExpected)
            await e.ReplyAsync(Role == ScenarioRole.Host ? HostReply(e.Message) : new SecsMessage(e.Message.Stream, 0, false));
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

    /// <summary>Host replies to equipment-initiated primaries (SEMI E5 / E30).</summary>
    internal static SecsMessage HostReply(SecsMessage m) => (m.Stream, m.Function) switch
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
                        return;
                    }
                    Log.Info($"S1F13 not accepted, retrying in {CommDelay.TotalSeconds:0}s");
                }
                catch (Exception ex) { Log.Info($"S1F13 failed: {ex.Message}"); }
                await Task.Delay(CommDelay);
            }
        }
        finally { _establishing = false; }
    }
}
