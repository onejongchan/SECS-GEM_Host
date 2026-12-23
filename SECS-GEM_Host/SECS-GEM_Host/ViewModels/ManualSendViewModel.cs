using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using log4net;
using SecsGem;
using SecsGem.Simulation;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>"수동 송신": 표준 메시지 목록에서 골라 SML을 고쳐 바로 보낸다. 자주 쓰면 메시지 설정으로 저장한다.</summary>
public sealed partial class ManualSendViewModel : ObservableObject
{
    static readonly ILog FileLog = LogManager.GetLogger(typeof(ManualSendViewModel));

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

    readonly SecsSession _session;
    readonly UiLogAppender _log;
    readonly SettingsViewModel _settings;
    readonly MessagesViewModel _messages;
    readonly Navigator _navigator;
    readonly IDialogs _dialogs;

    [ObservableProperty] string s = "";
    [ObservableProperty] string f = "";
    [ObservableProperty] bool w = true;
    [ObservableProperty] string sml = "";
    [ObservableProperty] string searchText = "";
    [ObservableProperty] MessageSpec? selectedTemplate;

    public ManualSendViewModel(SecsSession session, UiLogAppender log, SettingsViewModel settings, MessagesViewModel messages,
        Navigator navigator, IDialogs dialogs)
    {
        _session = session;
        _log = log;
        _settings = settings;
        _messages = messages;
        _navigator = navigator;
        _dialogs = dialogs;
        var templates = new ListCollectionView(MessageCatalog.All.ToList());
        templates.GroupDescriptions.Add(new PropertyGroupDescription(nameof(MessageSpec.StreamTitle)));
        templates.Filter = o => o is MessageSpec m && m.IsSentBy(equipment: _settings.Role == ScenarioRole.Equipment)
                                && $"{m.Id} {m.Name} {m.Description}".Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase);
        Templates = templates;
        settings.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SettingsViewModel.Role)) Templates.Refresh(); };
    }

    /// <summary>지금 역할이 보내는 표준 메시지. 스트림별로 묶고 검색어(SxFy·이름·설명)로 거른다.</summary>
    public ICollectionView Templates { get; }

    /// <summary>라이브러리 로그(SEND/RECV SML)와 앱 로그가 UiLogAppender를 거쳐 여기에 쌓인다.</summary>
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

    // concurrent: another message may be sent while one is still waiting for its reply (T3)
    [RelayCommand(AllowConcurrentExecutions = true)]
    async Task Send()
    {
        if (Build() is not { } message) return;
        try { await _session.Connection.SendAsync(message); }
        catch (Exception ex) { FileLog.Info($"SEND {message.Name} failed: {ex.Message}"); }
    }

    /// <summary>지금 메시지를 메시지 설정으로 저장하고 메시지 화면에서 연다 (항목 이름·변수는 거기서 붙인다).</summary>
    [RelayCommand]
    void SaveAsPreset()
    {
        if (Build() is not { } message) return;
        var name = SelectedTemplate is { } t && t.Message.Stream == message.Stream && t.Message.Function == message.Function
            ? $"{message.Name} {t.Name}" : message.Name;
        _messages.CreateFrom(message, name);
        _navigator.Current = Page.Messages;
    }

    [RelayCommand]
    void ClearLog() => Log.Clear();

    SecsMessage? Build()
    {
        try
        {
            var body = string.Join("\n", Sml.Split('\n').Select(StripComment));
            return new SecsMessage(byte.Parse(S), byte.Parse(F), W, string.IsNullOrWhiteSpace(body) ? null : Item.Parse(body));
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            _dialogs.Info($"메시지 형식 오류: {ex.Message}");
            return null;
        }
    }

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
