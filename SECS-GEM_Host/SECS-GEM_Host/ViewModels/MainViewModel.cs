using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SECS_GEM_Host.Secs;
using static SECS_GEM_Host.Secs.SecsItem;

namespace SECS_GEM_Host.ViewModels;

public partial class MainViewModel : ObservableObject
{
    const int MaxLogLines = 2000;

    static readonly Dictionary<string, (byte S, byte F, string Sml)> Templates = new()
    {
        ["S1F1 Are You There"] = (1, 1, ""),
        ["S1F13 Establish Comm"] = (1, 13, "<L>"),
        ["S1F3 Status Variables"] = (1, 3, "<L\n  <U4 1>\n  <U4 2>\n>"),
        ["S2F13 EC Values"] = (2, 13, "<L\n  <U4 1>\n>"),
        ["S2F33 Define Report"] = (2, 33,
            "<L\n  <U4 1>                   * DATAID\n  <L\n    <L\n      <U4 100>             * RPTID\n      <L\n        <U4 1>             * VID\n        <U4 2>\n      >\n    >\n  >\n>"),
        ["S2F35 Link Event"] = (2, 35,
            "<L\n  <U4 1>                   * DATAID\n  <L\n    <L\n      <U4 1000>            * CEID\n      <L\n        <U4 100>           * RPTID\n      >\n    >\n  >\n>"),
        ["S2F37 Enable Event"] = (2, 37, "<L\n  <BOOLEAN T>               * CEED\n  <L\n    <U4 1000>              * CEID (empty = all)\n  >\n>"),
        ["S2F41 Remote Command"] = (2, 41,
            "<L\n  <A \"START\">               * RCMD\n  <L\n    <L\n      <A \"LOTID\">         * CPNAME\n      <A \"LOT001\">        * CPVAL\n    >\n  >\n>"),
    };

    readonly HsmsHost _host;

    [ObservableProperty] string ip = "127.0.0.1";
    [ObservableProperty] string port = "5000";
    [ObservableProperty] string deviceId = "0";
    [ObservableProperty] string state = "Disconnected";
    [ObservableProperty] string s = "";
    [ObservableProperty] string f = "";
    [ObservableProperty] bool w = true;
    [ObservableProperty] string sml = "";
    [ObservableProperty] string? selectedTemplate;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(DisconnectCommand))]
    bool isRunning;

    public MainViewModel(HsmsHost host, VidQueryViewModel vidQuery)
    {
        _host = host;
        VidQuery = vidQuery;
        _host.Log += AddLog;
        _host.PrimaryHandler = HandlePrimary;
        _host.StateChanged += newState => OnUi(() =>
        {
            State = newState;
            if (newState == "Selected") _ = TrySendAsync(new SecsMessage(1, 13, true, L()));
        });
    }

    public VidQueryViewModel VidQuery { get; }
    public IEnumerable<string> TemplateNames => Templates.Keys;
    public ObservableCollection<string> Log { get; } = new();

    partial void OnSelectedTemplateChanged(string? value)
    {
        if (value == null) return;
        var t = Templates[value];
        S = t.S.ToString();
        F = t.F.ToString();
        W = true;
        Sml = t.Sml;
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
        _host.Start(Ip.Trim(), portNo, id);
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
            msg = new SecsMessage(byte.Parse(S), byte.Parse(F), W, ParseSml(body));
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

    /// <summary>Default host replies to equipment-initiated primaries.</summary>
    static SecsMessage? HandlePrimary(SecsMessage m) => (m.S, m.F) switch
    {
        (1, 1) => new(1, 2, false, L()),
        (1, 13) => new(1, 14, false, L(B(0), L())),   // COMMACK 0
        (5, 1) => new(5, 2, false, B(0)),              // ACKC5 0
        (6, 11) => new(6, 12, false, B(0)),            // ACKC6 0
        _ => new(m.S, 0, false, null),                 // SxF0 abort for anything unhandled
    };

    async Task TrySendAsync(SecsMessage m)
    {
        try { await _host.SendAsync(m); }
        catch (Exception ex) { AddLog($"SEND S{m.S}F{m.F} failed: {ex.Message}"); }
    }

    void AddLog(string text)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {text}";
        OnUi(() =>
        {
            Log.Add(line);
            if (Log.Count > MaxLogLines) Log.RemoveAt(0);
        });
    }

    // HsmsHost raises events on socket threads; bound collections must change on the UI thread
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
