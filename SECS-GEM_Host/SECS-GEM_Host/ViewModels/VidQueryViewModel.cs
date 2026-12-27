using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem;

namespace SECS_GEM_Host.ViewModels;

/// <summary>"SVID / ECVID" tab: sends the IDs typed one per line as S1F3 (SVID) or S2F13 (ECVID) and lists the values.</summary>
public partial class VidQueryViewModel : ObservableObject
{
    [ObservableProperty] bool isEcvid;
    [ObservableProperty] string request = "";
    [ObservableProperty] string response = "";

    public VidQueryViewModel(SendTarget target) => Target = target;

    public SendTarget Target { get; }

    [RelayCommand]
    async Task Send()
    {
        var ids = new List<Item>();
        foreach (var line in Request.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // shortcut: IDs go out as U4, change the format here if the equipment defines SVID/ECID as U2 or A.
            if (!uint.TryParse(line, out var id)) { Response = $"잘못된 ID: {line}"; return; }
            ids.Add(Item.U4(id));
        }
        if (ids.Count == 0) { Response = "ID를 입력하세요."; return; }

        var body = Item.L(ids);
        try
        {
            var reply = await Target.Connection.SendAsync(IsEcvid ? new SecsMessage(2, 13, true, body) : new SecsMessage(1, 3, true, body));
            Response = reply is { Function: not 0, Item: { Format: SecsFormat.L } list }
                ? string.Join(Environment.NewLine, list.Items.Select(Display))
                : $"응답 오류: {reply?.Name}";
        }
        catch (Exception ex) { Response = $"오류: {ex.Message}"; }
    }

    [RelayCommand]
    void Clear() => Response = "";

    // one line per value so Response lines up with Request
    static string Display(Item v) => v.Format switch
    {
        SecsFormat.A or SecsFormat.J => v.GetString(),
        SecsFormat.C2 => TextOf(v) ?? v.ToString(),
        SecsFormat.L => v.ToString().ReplaceLineEndings(" "),
        SecsFormat.Boolean => string.Join(" ", v.GetValues<bool>().Select(b => b ? "true" : "false")),
        SecsFormat.F4 => Join(v.GetValues<float>()),
        SecsFormat.F8 => Join(v.GetValues<double>()),
        _ => Join(v.GetValues<decimal>()), // every integer format (B, I1~I8, U1~U8) fits in decimal exactly
    };

    static string Join<T>(T[] values) where T : IFormattable =>
        string.Join(" ", values.Select(x => x.ToString(null, CultureInfo.InvariantCulture)));

    // C2 in a character set the library cannot read (e.g. EUC-KR) is shown as its SML bytes
    static string? TextOf(Item c2)
    {
        try { return c2.GetString(); }
        catch (InvalidOperationException) { return null; }
    }
}
