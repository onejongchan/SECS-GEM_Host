using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using log4net;
using SecsGem;
using SecsGem.Simulation;
using SECS_GEM_Host.Services;
using static SecsGem.Item;

namespace SECS_GEM_Host.ViewModels;

public partial class MainViewModel : ObservableObject
{
    static readonly TimeSpan CommDelay = TimeSpan.FromSeconds(10); // E30 establish-communications retry delay
    static readonly ILog FileLog = LogManager.GetLogger(typeof(MainViewModel));

    // Templates 창: 표준 메시지 목록(시뮬레이터와 같은 MessageCatalog) 중 호스트가 보내는 것.
    // 아래 메시지는 지금까지 쓰던 본문("* ..."은 필드 설명 주석)을 그대로 쓰고, 나머지는 목록의 예제 본문을 쓴다.
    static readonly Dictionary<(byte S, byte F), string> OwnBodies = new()
    {
        [(1, 3)] = "<L\n  <U4 1>\n  <U4 2>\n>",
        [(2, 13)] = "<L\n  <U4 1>\n>",
        [(2, 33)] = "<L\n  <U4 1>                   * DATAID\n  <L\n    <L\n      <U4 100>             * RPTID\n      <L\n        <U4 1>             * VID\n        <U4 2>\n      >\n    >\n  >\n>",
        [(2, 35)] = "<L\n  <U4 1>                   * DATAID\n  <L\n    <L\n      <U4 1000>            * CEID\n      <L\n        <U4 100>           * RPTID\n      >\n    >\n  >\n>",
        [(2, 37)] = "<L\n  <BOOLEAN T>               * CEED\n  <L\n    <U4 1000>              * CEID (empty = all)\n  >\n>",
        [(2, 41)] = "<L\n  <A \"START\">               * RCMD\n  <L\n    <L\n      <A \"LOTID\">         * CPNAME\n      <A \"LOT001\">        * CPVAL\n    >\n  >\n>",
    };

    readonly HsmsConnection _host;
    readonly UiLogAppender _log;
    bool _establishing;

    [ObservableProperty] string ip = "127.0.0.1";
    [ObservableProperty] string port = "5000";
    [ObservableProperty] string deviceId = "0";
    [ObservableProperty] string state = nameof(HsmsState.NotConnected);
    [ObservableProperty] string s = "";
    [ObservableProperty] string f = "";
    [ObservableProperty] bool w = true;
    [ObservableProperty] string sml = "";
    [ObservableProperty] string searchText = "";
    [ObservableProperty] MessageSpec? selectedTemplate;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(DisconnectCommand))]
    bool isRunning;

    public MainViewModel(HsmsConnection host, VidQueryViewModel vidQuery, UiLogAppender log)
    {
        _host = host;
        _log = log;
        VidQuery = vidQuery;
        var templates = new ListCollectionView(MessageCatalog.All.Where(m => m.IsSentBy(equipment: false)).ToList());
        templates.GroupDescriptions.Add(new PropertyGroupDescription(nameof(MessageSpec.StreamTitle)));
        templates.Filter = o => o is MessageSpec m && $"{m.Id} {m.Name} {m.Description}".Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase);
        Templates = templates;
        _host.PrimaryMessageReceived += OnPrimary;
        _host.StateChanged += (_, newState) => OnUi(() =>
        {
            State = newState.ToString();
            if (newState == HsmsState.Selected) _ = EstablishCommunicationAsync();
        });
    }

    public VidQueryViewModel VidQuery { get; }

    /// <summary>호스트가 보내는 표준 메시지. 스트림별로 묶고 검색어(SxFy·이름·설명)로 거른다.</summary>
    public ICollectionView Templates { get; }

    /// <summary>라이브러리 로그와 AddLog가 UiLogAppender를 거쳐 여기에 쌓인다.</summary>
    public ObservableCollection<string> Log => _log.Lines;

    partial void OnSearchTextChanged(string value) => Templates.Refresh();

    partial void OnSelectedTemplateChanged(MessageSpec? value)
    {
        if (value == null) return;
        var m = value.Message;
        S = m.Stream.ToString();
        F = m.Function.ToString();
        W = m.ReplyExpected;
        // 목록 SML의 리스트 개수 [n]은 뺀다: 남겨 두면 항목을 더하거나 지울 때마다 개수가 안 맞는다는 오류가 난다
        Sml = OwnBodies.TryGetValue((m.Stream, m.Function), out var own) ? own
            : m.Item is null ? "" : Regex.Replace(m.Item.ToString(), @"(?m)^( *<L) \[\d+\]", "$1");
    }

    bool CanConnect() => !IsRunning;

    [RelayCommand(CanExecute = nameof(CanConnect))]
    void Connect()
    {
        if (!int.TryParse(Port, out var portNo) || portNo is < 1 or > 65535
            || !ushort.TryParse(DeviceId, out var id) || id > 32767)
        {
            AddLog("Port(1~65535) / Device ID(0~32767) 값을 확인하세요.");
            return;
        }
        _host.Options.IpAddress = Ip.Trim();
        _host.Options.Port = portNo;
        _host.Options.DeviceId = id;
        _host.Start();
        IsRunning = true;
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    async Task Disconnect()
    {
        await _host.StopAsync();
        IsRunning = false;
    }

    // concurrent: another message may be sent while one is still waiting for its reply (T3)
    [RelayCommand(AllowConcurrentExecutions = true)]
    async Task Send()
    {
        SecsMessage msg;
        try
        {
            var body = string.Join("\n", Sml.Split('\n').Select(StripComment));
            msg = new SecsMessage(byte.Parse(S), byte.Parse(F), W, string.IsNullOrWhiteSpace(body) ? null : Item.Parse(body));
        }
        catch (Exception ex)
        {
            AddLog($"메시지 형식 오류: {ex.Message}");
            return;
        }
        await TrySendAsync(msg);
    }

    [RelayCommand]
    void ClearLog() => Log.Clear();

    // async void 이벤트 처리기: 예외가 밖으로 나가면 프로세스가 죽으니 여기서 로그로 남긴다
    async void OnPrimary(object? sender, PrimaryMessageEventArgs e)
    {
        try
        {
            if (e.Message.ReplyExpected) await e.ReplyAsync(HandlePrimary(e.Message));
        }
        catch (Exception ex) { AddLog($"{e.Message.Name} 회신 실패: {ex.Message}"); }
    }

    /// <summary>Host replies to equipment-initiated primaries (SEMI E5 / E30).</summary>
    static SecsMessage HandlePrimary(SecsMessage m) => (m.Stream, m.Function) switch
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
            while (_host.State == HsmsState.Selected)
            {
                try
                {
                    var reply = await _host.SendAsync(new SecsMessage(1, 13, true, L()));
                    if (reply?.Item is { Format: SecsFormat.L, Count: > 0 } body
                        && body[0] is { Format: SecsFormat.B or SecsFormat.U1, Count: 1 } commack && commack.GetValue<byte>() == 0)
                    {
                        AddLog("Communication established (COMMACK 0)");
                        return;
                    }
                    AddLog($"S1F13 not accepted, retrying in {CommDelay.TotalSeconds:0}s");
                }
                catch (Exception ex) { AddLog($"S1F13 failed: {ex.Message}"); }
                await Task.Delay(CommDelay);
            }
        }
        finally { _establishing = false; }
    }

    async Task TrySendAsync(SecsMessage m)
    {
        try { await _host.SendAsync(m); }
        catch (Exception ex) { AddLog($"SEND {m.Name} failed: {ex.Message}"); }
    }

    // log4net 한 길로: 파일(logs\yyyy-MM-dd.log)과 화면(UiLogAppender)에 같이 남는다
    static void AddLog(string text) => FileLog.Info(text);

    // the library raises events on a background thread; bound properties must change on the UI thread
    static void OnUi(Action action) => Application.Current.Dispatcher.InvokeAsync(action);

    // "* ..." outside quotes is a comment in the editor
    static string StripComment(string line)
    {
        bool inQuote = false;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') inQuote = !inQuote;
            else if (line[i] == '*' && !inQuote) return line[..i];
        }
        return line;
    }
}
