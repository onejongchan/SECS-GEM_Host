using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>위쪽 탭 하나: 화면과 그 뷰모델.</summary>
public sealed record NavItem(Page Page, string Title, object Content);

/// <summary>창 전체: 위쪽 탭과 역할·연결, 아래쪽 상태 표시줄. 화면은 탭에서 고른 뷰모델을 DataTemplate으로 그린다.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    readonly SecsSession _session;
    readonly ProjectStore _store;
    readonly Navigator _navigator;
    readonly IDialogs _dialogs;
    readonly ScenariosViewModel _scenarios;
    readonly MessagesViewModel _messages;

    [ObservableProperty] NavItem selectedPage;
    [ObservableProperty] HsmsState state;

    /// <summary>상태 표시줄의 연결 정보 (칸마다 하나). 오프라인이면 비어 있다.</summary>
    [ObservableProperty] IReadOnlyList<string> link = Array.Empty<string>();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(DisconnectCommand))]
    bool isStarted;

    public MainViewModel(SecsSession session, ProjectStore store, Navigator navigator, IDialogs dialogs, SettingsViewModel settings,
        ScenariosViewModel scenarios, MessagesViewModel messages, HistoryViewModel history, ManualSendViewModel manualSend, VidQueryViewModel vidQuery)
    {
        _session = session;
        _store = store;
        _navigator = navigator;
        _dialogs = dialogs;
        _scenarios = scenarios;
        _messages = messages;
        Settings = settings;
        Pages = new NavItem[]
        {
            new(Page.Scenarios, "시나리오", scenarios),
            new(Page.Messages, "메시지", messages),
            new(Page.History, "실행 이력", history),
            new(Page.ManualSend, "수동 송신", manualSend),
            new(Page.VidQuery, "SVID / ECVID", vidQuery),
            new(Page.Settings, "환경 설정", settings),
        };
        selectedPage = Pages[0];
        navigator.PropertyChanged += OnNavigatorChanged;
        session.Changed += () => Ui.Post(() =>
        {
            State = session.Connection.State;
            IsStarted = session.IsStarted;
            var o = session.Connection.Options;
            Link = IsStarted
                ? new[] { Options.RoleText(session.Role), $"{o.Mode}", $"{o.IpAddress}:{o.Port}", $"Device ID {o.DeviceId}", $"T3 {o.T3.TotalSeconds:0.###}초" }
                : Array.Empty<string>();
        });
        if (store.Problems.Count > 0)
            Ui.Post(() => dialogs.Info($"읽지 못한 파일이 있습니다 (파일은 그대로 두었습니다):\n\n{string.Join("\n", store.Problems)}"));
    }

    public IReadOnlyList<NavItem> Pages { get; }

    public SettingsViewModel Settings { get; }

    public string ProjectFolder => _store.Root;

    public string StateText => State switch
    {
        HsmsState.Selected => "연결됨 (SELECTED)",
        HsmsState.Connected => "TCP 연결됨, Select 대기",
        _ => IsStarted ? "연결 대기 중" : "오프라인",
    };

    partial void OnStateChanged(HsmsState value) => OnPropertyChanged(nameof(StateText));

    partial void OnIsStartedChanged(bool value) => OnPropertyChanged(nameof(StateText));

    // 화면을 떠날 때 저장하지 않은 편집이 있으면 물어본다
    partial void OnSelectedPageChanged(NavItem? oldValue, NavItem newValue)
    {
        if (oldValue?.Page == Page.Scenarios && newValue.Page != Page.Scenarios && !_scenarios.ConfirmLeave()
            || oldValue?.Page == Page.Messages && newValue.Page != Page.Messages && !_messages.ConfirmLeave())
        {
            Ui.Post(() => SelectedPage = oldValue!);
            return;
        }
        _navigator.Current = newValue.Page;
    }

    void OnNavigatorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Pages.FirstOrDefault(p => p.Page == _navigator.Current) is { } page && page != SelectedPage) SelectedPage = page;
    }

    /// <summary>Ctrl+S: 지금 화면의 [저장].</summary>
    [RelayCommand]
    void Save() => Run(SelectedPage.Page switch
    {
        Page.Scenarios => _scenarios.SaveCommand,
        Page.Messages => _messages.SaveCommand,
        Page.Settings => Settings.SaveCommand,
        _ => null,
    });

    /// <summary>Ctrl+Z, Ctrl+Y: 흐름 편집의 취소와 복구.</summary>
    [RelayCommand]
    void Undo() => Run(SelectedPage.Page == Page.Scenarios ? _scenarios.UndoCommand : null);

    [RelayCommand]
    void Redo() => Run(SelectedPage.Page == Page.Scenarios ? _scenarios.RedoCommand : null);

    static void Run(ICommand? command)
    {
        if (command?.CanExecute(null) == true) command.Execute(null);
    }

    bool CanConnect() => !IsStarted;

    [RelayCommand(CanExecute = nameof(CanConnect))]
    void Connect()
    {
        if (Settings.Apply() is { } error)
        {
            _dialogs.Info(error + "\n\n환경 설정에서 고치세요.");
            return;
        }
        try { _session.Start(_store.Settings); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { _dialogs.Info($"연결을 시작하지 못했습니다: {ex.Message}"); }
    }

    [RelayCommand(CanExecute = nameof(IsStarted))]
    async Task Disconnect()
    {
        _scenarios.StopRun();
        await _session.StopAsync();
    }
}
