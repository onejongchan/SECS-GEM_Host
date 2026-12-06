using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SECS_GEM_Host.Secs;

namespace SECS_GEM_Host.ViewModels;

/// <summary>"SVID / ECVID" tab: sends the IDs typed one per line as S1F3 (SVID) or S2F13 (ECVID) and lists the values.</summary>
public partial class VidQueryViewModel : ObservableObject
{
    readonly HsmsHost _host;

    [ObservableProperty] bool isEcvid;
    [ObservableProperty] string request = "";
    [ObservableProperty] string response = "";

    public VidQueryViewModel(HsmsHost host) => _host = host;

    [RelayCommand]
    async Task Send()
    {
        var ids = new List<SecsItem>();
        foreach (var line in Request.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // shortcut: IDs go out as U4, change the format here if the equipment defines SVID/ECID as U2 or A.
            if (!uint.TryParse(line, out var id)) { Response = $"잘못된 ID: {line}"; return; }
            ids.Add(new SecsItem(SecsFormat.U4, new[] { id }));
        }
        if (ids.Count == 0) { Response = "Request에 ID를 입력하세요."; return; }

        var body = SecsItem.L(ids.ToArray());
        try
        {
            var reply = await _host.SendAsync(IsEcvid ? new SecsMessage(2, 13, true, body) : new SecsMessage(1, 3, true, body));
            Response = reply is { F: not 0, Body: { Format: SecsFormat.L } list }
                ? string.Join(Environment.NewLine, list.Items.Select(Display))
                : $"응답 오류: S{reply?.S}F{reply?.F}";
        }
        catch (Exception ex) { Response = $"오류: {ex.Message}"; }
    }

    [RelayCommand]
    void Clear() => Response = "";

    // one line per value so Response lines up with Request
    static string Display(SecsItem v) => v.Format switch
    {
        SecsFormat.A or SecsFormat.J => (string)v.Value,
        SecsFormat.C2 => SecsItem.C2Text((byte[])v.Value) ?? v.ToSml(),
        SecsFormat.L => v.ToSml().ReplaceLineEndings(" "),
        SecsFormat.Boolean => string.Join(" ", ((bool[])v.Value).Select(b => b ? "true" : "false")),
        _ => string.Join(" ", ((Array)v.Value).Cast<object>().Select(x => Convert.ToString(x, CultureInfo.InvariantCulture))),
    };
}
