using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem;
using SecsGem.Simulation;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>환경 설정: 역할, 연결(IP, Port, Device ID, Active/Passive), 타이머, 고객사나 장비마다 따로 두는 프로젝트.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    const string ZipFiles = "프로젝트 (*.zip)|*.zip";

    readonly ProjectStore _store;
    readonly ProjectFolders _folders;
    readonly Navigator _navigator;
    readonly IDialogs _dialogs;

    [ObservableProperty] ScenarioRole role;
    [ObservableProperty] HsmsMode mode;
    [ObservableProperty] string ip;
    [ObservableProperty] string port;
    [ObservableProperty] string deviceId;
    [ObservableProperty] string t3;
    [ObservableProperty] string t5;
    [ObservableProperty] string t6;
    [ObservableProperty] string t7;
    [ObservableProperty] string t8;
    [ObservableProperty] string linktest;
    [ObservableProperty] string status = "";

    [ObservableProperty] IReadOnlyList<string> projects;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenProjectCommand))]
    string project;

    [ObservableProperty] string newProject = "";

    /// <summary>새 프로젝트에 지금 것의 설정과 메시지, 시나리오, 장비 구성, Job을 복사한다. 아니면 예제가 든 새것.</summary>
    [ObservableProperty] bool copyProject = true;

    public SettingsViewModel(ProjectStore store, ProjectFolders folders, Navigator navigator, IDialogs dialogs)
    {
        _store = store;
        _folders = folders;
        _navigator = navigator;
        _dialogs = dialogs;
        projects = folders.Names;
        project = store.Name;
        var s = store.Settings;
        role = s.Role;
        mode = s.Mode;
        ip = s.IpAddress;
        port = s.Port.ToString(CultureInfo.InvariantCulture);
        deviceId = s.DeviceId.ToString(CultureInfo.InvariantCulture);
        (t3, t5, t6) = (Text(s.T3), Text(s.T5), Text(s.T6));
        (t7, t8, linktest) = (Text(s.T7), Text(s.T8), Text(s.Linktest));

        static string Text(double seconds) => seconds.ToString(CultureInfo.InvariantCulture);
    }

    public IReadOnlyList<Option<ScenarioRole>> Roles => Options.Roles;

    public IReadOnlyList<Option<HsmsMode>> Modes => Options.Modes;

    public string DataFolder => _store.Root;

    /// <summary>읽지 못한 파일 (있으면 화면에 보인다).</summary>
    public string Problems => string.Join(Environment.NewLine, _store.Problems);

    // 역할을 바꾸면 보통 쓰는 접속 방식으로: 호스트는 장비에 접속하고, 장비는 접속을 기다린다
    partial void OnRoleChanged(ScenarioRole value) => Mode = value == ScenarioRole.Equipment ? HsmsMode.Passive : HsmsMode.Active;

    /// <summary>화면 값을 검사해 저장한다. 틀리면 오류 글자, 맞으면 null.</summary>
    public string? Apply()
    {
        if (!int.TryParse(Port, out int portNo) || portNo is < 1 or > 65535) return "Port는 1~65535입니다.";
        if (!ushort.TryParse(DeviceId, out ushort id) || id > 32767) return "Device ID는 0~32767입니다.";
        if (!Seconds(T3, 1, out double t3)) return "T3는 1~600초입니다.";
        if (!Seconds(T5, 1, out double t5)) return "T5는 1~600초입니다.";
        if (!Seconds(T6, 1, out double t6)) return "T6는 1~600초입니다.";
        if (!Seconds(T7, 1, out double t7)) return "T7은 1~600초입니다.";
        if (!Seconds(T8, 1, out double t8)) return "T8은 1~600초입니다.";
        if (!Seconds(Linktest, 0, out double linktest)) return "Linktest 주기는 0~600초입니다. 0이면 보내지 않습니다.";
        if (string.IsNullOrWhiteSpace(Ip)) return "IP를 넣으세요 (Passive는 열어 둘 주소, 0.0.0.0 = 모든 NIC).";
        var s = _store.Settings;
        (s.Role, s.Mode, s.IpAddress, s.Port, s.DeviceId) = (Role, Mode, Ip.Trim(), portNo, id);
        (s.T3, s.T5, s.T6, s.T7, s.T8, s.Linktest) = (t3, t5, t6, t7, t8, linktest);
        _store.SaveSettings();
        return null;

        static bool Seconds(string text, double min, out double seconds) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) && seconds >= min && seconds <= 600;
    }

    [RelayCommand]
    void Save() => Status = Apply() ?? $"저장했습니다 ({DateTime.Now:HH:mm:ss}). 다음 연결부터 적용됩니다.";

    bool CanOpenProject() => Project != _store.Name;

    [RelayCommand(CanExecute = nameof(CanOpenProject))]
    async Task OpenProject()
    {
        await _navigator.OpenProjectAsync(Project);
        Project = _store.Name; // 열지 않기로 했으면 지금 것으로 되돌린다
    }

    [RelayCommand]
    async Task CreateProject()
    {
        var name = NewProject.Trim();
        if (!TryFile(() => _folders.Create(name, CopyProject ? _store.Name : null))) return;
        (Projects, NewProject) = (_folders.Names, "");
        await _navigator.OpenProjectAsync(name);
    }

    /// <summary>[내보내기]: 지금 프로젝트를 결과까지 zip 하나로.</summary>
    [RelayCommand]
    void ExportProject()
    {
        if (_dialogs.SaveFile(_store.Name == ProjectFolders.First ? "SECS-GEM_Host.zip" : $"{_store.Name}.zip", ZipFiles) is { } file && TryFile(() => _folders.Export(_store.Name, file)))
            _dialogs.Info($"저장했습니다: {file}");
    }

    /// <summary>[가져오기]: 내보낸 zip을 새 프로젝트로 넣고 연다.</summary>
    [RelayCommand]
    async Task ImportProject()
    {
        string name = "";
        if (_dialogs.OpenFile(ZipFiles, "") is not { } file || !TryFile(() => name = _folders.Import(file))) return;
        Projects = _folders.Names;
        await _navigator.OpenProjectAsync(name);
    }

    bool TryFile(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _dialogs.Info(ex.Message);
            return false;
        }
    }

    [RelayCommand]
    void OpenFolder() => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_store.Root}\"") { UseShellExecute = true });

    [RelayCommand]
    void RestoreSamples()
    {
        int added = SampleProject.AddTo(_store);
        _dialogs.Info(added == 0 ? "예제가 모두 있습니다 (이름이 같은 예제는 덮어쓰지 않습니다)." : $"예제 {added}개를 다시 넣었습니다.");
    }
}
