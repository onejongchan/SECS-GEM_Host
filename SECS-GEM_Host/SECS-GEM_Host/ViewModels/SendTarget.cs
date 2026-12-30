using CommunityToolkit.Mvvm.ComponentModel;
using SecsGem;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>수동 송신, 목록 화면과 값 확인 창의 "보낼 곳": 기본 연결이나, 장비 구성으로 연결한 장비 하나.</summary>
public sealed partial class SendTarget : ObservableObject
{
    const string Default = "기본 연결";

    readonly SecsSession _session;
    readonly LineSession _line;

    [ObservableProperty] IReadOnlyList<string> names = new[] { Default };
    [ObservableProperty] string name = Default;

    public SendTarget(SecsSession session, LineSession line)
    {
        _session = session;
        _line = line;
        line.Changed += OnLineChanged;
    }

    /// <summary>고른 연결. 끊긴 장비면 InvalidOperationException.</summary>
    public HsmsConnection Connection => Name == Default ? _session.Connection : _line.Connection(Name);

    // 끊어도 목록은 그대로 둔다: 고른 장비 대신 기본 연결로 보내지 않게
    void OnLineChanged()
    {
        if (_line.Line is not { } line) return;
        var now = line.Equipments.Select(e => e.Name).Prepend(Default).ToArray();
        if (now.SequenceEqual(Names)) return;
        string wanted = Name; // 목록을 바꾸면 콤보 상자가 고른 것을 잠시 비운다
        Names = now;
        Name = now.Contains(wanted) ? wanted : Default;
    }
}
