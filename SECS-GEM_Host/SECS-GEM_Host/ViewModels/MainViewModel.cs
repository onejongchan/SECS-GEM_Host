using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem;
using SecsGem.Simulation;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>위쪽 탭 하나: 화면과 그 뷰모델.</summary>
public sealed record NavItem(Page Page, string Title, object Content);

/// <summary>
/// 창 전체: 위쪽 탭과 역할·연결, 아래쪽 상태 표시줄. 화면은 탭에서 고른 뷰모델을 DataTemplate으로 그린다.
/// Job / Lot과 장비 설정 화면에서는 [연결]과 상태 표시줄이 장비 구성의 연결을, 다른 화면에서는 기본 연결을 가리킨다.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    readonly SecsSession _session;
    readonly LineSession _line;
    readonly ProjectStore _store;
    readonly Navigator _navigator;
    readonly IDialogs _dialogs;
    readonly ScenariosViewModel _scenarios;
    readonly SuitesViewModel _suites;
    readonly MessagesViewModel _messages;
    readonly JobsViewModel _jobs;
    readonly LinesViewModel _lines;
    readonly CommLogViewModel _log;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLine))]
    NavItem selectedPage;

    [ObservableProperty] HsmsState state;

    /// <summary>[연결] 옆에 보이는 장비 구성: 연결한 것, 아직이면 연결할 것.</summary>
    [ObservableProperty] string lineName = "";

    /// <summary>상태 표시줄의 연결 정보 (칸마다 하나). 오프라인이면 비어 있다.</summary>
    [ObservableProperty] IReadOnlyList<string> link = Array.Empty<string>();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(DisconnectCommand))]
    bool isStarted;

    public MainViewModel(SecsSession session, LineSession line, ProjectStore store, Navigator navigator, IDialogs dialogs, SettingsViewModel settings,
        ScenariosViewModel scenarios, SuitesViewModel suites, JobsViewModel jobs, LinesViewModel lines, MessagesViewModel messages, HistoryViewModel history, ManualSendViewModel manualSend, IdListViewModel idList,
        CommLogViewModel log)
    {
        _session = session;
        _line = line;
        _store = store;
        _navigator = navigator;
        _dialogs = dialogs;
        _scenarios = scenarios;
        _suites = suites;
        _messages = messages;
        _jobs = jobs;
        _lines = lines;
        _log = log;
        Settings = settings;
        Pages = new NavItem[]
        {
            new(Page.Scenarios, "시나리오", scenarios),
            new(Page.Suites, "연속 실행", suites),
            new(Page.Jobs, "Job / Lot", jobs),
            new(Page.Lines, "장비 설정", lines),
            new(Page.Messages, "메시지", messages),
            new(Page.History, "실행 이력", history),
            new(Page.ManualSend, "수동 송신", manualSend),
            new(Page.IdList, "SVID / ECID / CEID", idList),
            new(Page.Settings, "환경 설정", settings),
        };
        selectedPage = Pages[0];
        navigator.PropertyChanged += OnNavigatorChanged;
        session.Changed += () => Ui.Post(ShowConnection);
        line.Changed += ShowConnection;
        jobs.PropertyChanged += OnLineNamed;
        lines.PropertyChanged += OnLineNamed;
        if (store.Problems.Count > 0)
            Ui.Post(() => dialogs.Info($"읽지 못한 파일이 있습니다 (파일은 그대로 두었습니다):\n\n{string.Join("\n", store.Problems)}"));
    }

    public IReadOnlyList<NavItem> Pages { get; }

    public SettingsViewModel Settings { get; }

    public string Title => _store.Name == ProjectFolders.First ? "SECS/GEM Host" : $"{_store.Name} - SECS/GEM Host";

    public string ProjectFolder => _store.Root;

    /// <summary>장비 구성의 장비들에 연결하는 화면인가.</summary>
    public bool IsLine => SelectedPage.Page is Page.Jobs or Page.Lines;

    public string StateText => State switch
    {
        _ when IsLine => !IsStarted ? "오프라인" : State == HsmsState.Selected ? "준비됨" : "준비 중",
        HsmsState.Selected => "연결됨 (SELECTED)",
        HsmsState.Connected => "TCP 연결됨, Select 대기",
        _ => IsStarted ? "연결 대기 중" : "오프라인",
    };

    partial void OnStateChanged(HsmsState value) => OnPropertyChanged(nameof(StateText));

    partial void OnIsStartedChanged(bool value) => OnPropertyChanged(nameof(StateText));

    void OnLineNamed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(JobsViewModel.LineName)) ShowConnection();
    }

    void ShowConnection()
    {
        string[] now = Array.Empty<string>();
        LineName = _line.Line?.Name ?? (SelectedPage.Page == Page.Lines ? _lines.LineName : _jobs.LineName);
        if (IsLine)
        {
            IsStarted = _line.Host != null;
            if (_line.Host is { } host)
                now = _line.Line!.Equipments.Select(e => $"{e.Name} {e.Link.IpAddress}:{e.Link.Port} {host.Status(e.Name)}").ToArray();
            State = IsStarted && _line.Line!.Equipments.All(e => _line.Host!.IsReady(e.Name)) ? HsmsState.Selected : HsmsState.NotConnected;
        }
        else
        {
            State = _session.Connection.State;
            IsStarted = _session.IsStarted;
            var o = _session.Connection.Options;
            if (IsStarted) now = new[] { Options.RoleText(_session.Role), $"{o.Mode}", $"{o.IpAddress}:{o.Port}", $"Device ID {o.DeviceId}", $"T3 {o.T3.TotalSeconds:0.###}초", _session.Equipment }.Where(text => text.Length > 0).ToArray();
        }
        if (!now.SequenceEqual(Link)) Link = now;
        OnPropertyChanged(nameof(StateText)); // 화면만 바뀌어도 가리키는 연결이 달라진다
    }

    // 화면을 떠날 때 저장하지 않은 편집이 있으면 물어본다
    partial void OnSelectedPageChanged(NavItem? oldValue, NavItem newValue)
    {
        if (oldValue?.Page == Page.Scenarios && newValue.Page != Page.Scenarios && !_scenarios.ConfirmLeave()
            || oldValue?.Page == Page.Suites && newValue.Page != Page.Suites && !_suites.ConfirmLeave()
            || oldValue?.Page == Page.Messages && newValue.Page != Page.Messages && !_messages.ConfirmLeave()
            || oldValue?.Page == Page.Jobs && newValue.Page != Page.Jobs && !_jobs.ConfirmLeave()
            || oldValue?.Page == Page.Lines && newValue.Page != Page.Lines && !_lines.ConfirmLeave())
        {
            Ui.Post(() => SelectedPage = oldValue!);
            return;
        }
        _navigator.Current = newValue.Page;
        ShowConnection();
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
        Page.Suites => _suites.SaveCommand,
        Page.Messages => _messages.SaveCommand,
        Page.Jobs => _jobs.SaveCommand,
        Page.Lines => _lines.SaveCommand,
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

    /// <summary>주고받은 메시지를 따로 연 창에서 본다. 어느 화면에서나 연다.</summary>
    [RelayCommand]
    void ShowLog() => _dialogs.Show(_log);

    bool CanConnect() => !IsStarted;

    [RelayCommand(CanExecute = nameof(CanConnect))]
    async Task Connect()
    {
        if (IsLine)
        {
            if (SelectedPage.Page == Page.Lines) await _lines.ConnectAsync();
            else await _jobs.ConnectAsync();
            return;
        }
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
        if (IsLine)
        {
            await _jobs.DisconnectAsync();
            return;
        }
        _scenarios.StopRun();
        _suites.StopRun();
        await _session.StopAsync();
    }

    /// <summary>창을 닫거나 다른 프로젝트를 열기 전에: 저장하지 않은 편집과 실행 중인 일을 물어보고, 멈춰서 결과를 저장하고, 연결을 끊는다. 그만두기로 했으면 false.</summary>
    public async Task<bool> CloseAsync()
    {
        if (!_scenarios.ConfirmLeave() || !_suites.ConfirmLeave() || !_messages.ConfirmLeave() || !_jobs.ConfirmLeave() || !_lines.ConfirmLeave()) return false;
        if ((_session.Running ?? (_jobs.IsRunning ? "Job" : null)) is { } running && !_dialogs.Confirm($"{running} 실행 중입니다. 중지하고 닫을까요?")) return false;
        _scenarios.StopRun();
        _suites.StopRun();
        for (int i = 0; _session.Running != null && i < 50; i++) await Task.Delay(100); // 멈춘 실행의 결과가 저장될 때까지
        await _jobs.DisconnectAsync();
        await _session.StopAsync();
        return true;
    }
}
