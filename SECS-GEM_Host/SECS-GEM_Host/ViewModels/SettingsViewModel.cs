using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>환경 설정: 역할, 연결(IP·Port·Device ID·Active/Passive·T3), 프로젝트 폴더.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    readonly ProjectStore _store;
    readonly IDialogs _dialogs;

    [ObservableProperty] ScenarioRole role;
    [ObservableProperty] HsmsMode mode;
    [ObservableProperty] string ip;
    [ObservableProperty] string port;
    [ObservableProperty] string deviceId;
    [ObservableProperty] string t3;
    [ObservableProperty] string status = "";

    public SettingsViewModel(ProjectStore store, IDialogs dialogs)
    {
        _store = store;
        _dialogs = dialogs;
        var s = store.Settings;
        role = s.Role;
        mode = s.Mode;
        ip = s.IpAddress;
        port = s.Port.ToString(CultureInfo.InvariantCulture);
        deviceId = s.DeviceId.ToString(CultureInfo.InvariantCulture);
        t3 = s.T3.ToString(CultureInfo.InvariantCulture);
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
        if (!double.TryParse(T3, NumberStyles.Float, CultureInfo.InvariantCulture, out double t3) || t3 is < 1 or > 600) return "T3는 1~600초입니다.";
        if (string.IsNullOrWhiteSpace(Ip)) return "IP를 넣으세요 (Passive는 열어 둘 주소, 0.0.0.0 = 모든 NIC).";
        var s = _store.Settings;
        (s.Role, s.Mode, s.IpAddress, s.Port, s.DeviceId, s.T3) = (Role, Mode, Ip.Trim(), portNo, id, t3);
        _store.SaveSettings();
        return null;
    }

    [RelayCommand]
    void Save() => Status = Apply() ?? $"저장했습니다 ({DateTime.Now:HH:mm:ss}). 연결 중이면 다시 연결할 때 적용됩니다.";

    [RelayCommand]
    void OpenFolder() => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_store.Root}\"") { UseShellExecute = true });

    [RelayCommand]
    void RestoreSamples()
    {
        int added = SampleProject.AddTo(_store);
        _dialogs.Info(added == 0 ? "예제가 모두 있습니다 (이름이 같은 예제는 덮어쓰지 않습니다)." : $"예제 {added}개를 다시 넣었습니다.");
    }
}
