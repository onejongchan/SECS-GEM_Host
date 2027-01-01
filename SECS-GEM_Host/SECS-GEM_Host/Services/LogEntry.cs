using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using SecsGem;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host.Services;

/// <summary>통신 로그 한 줄: 주고받은 메시지 하나나, 연결과 오류 같은 알림 하나.</summary>
public sealed partial class LogEntry : ObservableObject
{
    // [Active 127.0.0.1:5000] SEND SystemBytes=60, 다음 줄부터 SML. 알림은 대괄호 뒤가 다르다
    static readonly Regex Header = new(@"^\[(?<link>[^\]\r\n]+)\] (?:(?<way>SEND|RECV) SystemBytes=(?<id>\d+)\r?\n(?=S(?<s>\d+)F(?<f>\d+)(?<w> W)?))?", RegexOptions.CultureInvariant);

    readonly string _text;
    readonly int _start; // 메시지면 SML, 알림이면 연결 뒤의 글이 시작하는 곳
    string _repeated = "";
    int _times = 1;
    string? _summary;
    bool? _isProblem;

    /// <summary>W 메시지의 회신이 오기까지 걸린 시간. 예: 35.2 ms, 없음</summary>
    [ObservableProperty] string reply = "";

    public LogEntry(DateTime time, string level, string text)
    {
        (Time, Level, _text) = (time, level, text);
        var header = Header.Match(text);
        (Link, _start) = (header.Groups["link"].Value, header.Length);
        if (!header.Groups["way"].Success) return;
        (IsMessage, Sent, SystemBytes) = (true, header.Groups["way"].Value == "SEND", header.Groups["id"].Value);
        (Stream, Function, Wait) = (byte.Parse(header.Groups["s"].Value), byte.Parse(header.Groups["f"].Value), header.Groups["w"].Success);
        if (Wait) reply = "없음";
    }

    public DateTime Time { get; }

    /// <summary>log4net의 단계. 예: DEBUG, WARN</summary>
    public string Level { get; }

    /// <summary>로그 파일에 적히는 글 전체 (시각과 단계는 빼고).</summary>
    public string Text => _text + _repeated;

    /// <summary>주고받은 메시지인가. 아니면 알림이다.</summary>
    public bool IsMessage { get; }

    /// <summary>어느 연결인지. 예: Active 127.0.0.1:5000</summary>
    public string Link { get; }

    /// <summary>그 연결의 이름: 장비 구성의 장비 이름이나 기본 연결.</summary>
    public string Place { get; set; } = "";

    public bool Sent { get; }

    public string SystemBytes { get; } = "";

    public byte Stream { get; }

    public byte Function { get; }

    public bool Wait { get; }

    /// <summary>SEMI 문서처럼 호스트(H)와 장비(E)로 쓴 방향.</summary>
    public string Direction { get; set; } = "";

    public string Name => IsMessage ? $"S{Stream}F{Function}{(Wait ? " W" : "")}" : "";

    public string Sml => IsMessage ? _text[_start..] : "";

    /// <summary>W 메시지면 그 회신, 회신이면 그 W 메시지. 아직 없으면 null.</summary>
    public LogEntry? Partner { get; private set; }

    /// <summary>값을 ", "로 이은 한 줄, 알림이면 그 글. 보이는 줄만 만들도록 처음 물을 때 만든다.</summary>
    public string Summary => _summary ??= IsMessage ? Read() is { } message ? ScenarioText.Summary(message) : "" : _text[_start..].Split('\n')[0].TrimEnd() + _repeated;

    /// <summary>경고와 오류, S9, 중단(F0), 거절한 회신.</summary>
    public bool IsProblem => _isProblem ??= !IsMessage ? Level is "WARN" or "ERROR" or "FATAL"
        : Stream == 9 || Function == 0 || ReplyCode.Of(Stream, Function) is { } code && ScenarioText.Find(Read()?.Item, code.Path) is { } item && !code.Accepts.Contains(ScenarioText.ValueText(item));

    /// <summary>이 메시지이거나 그 회신, 요청인가. Function이 null이면 그 Stream의 모든 메시지.</summary>
    public bool IsOf((byte Stream, byte? Function) message) => IsMessage && Stream == message.Stream && (message.Function is not { } f || (f + 1) / 2 == (Function + 1) / 2);

    /// <summary>같은 알림이 또 왔으면 (장비를 기다리는 동안의 연결 실패) 줄을 늘리지 않고 센다. 다른 글이면 false.</summary>
    public bool Repeat(LogEntry next)
    {
        if (IsMessage || next._text != _text) return false;
        _repeated = $" ({++_times:N0}번, 마지막 {next.Time:HH:mm:ss})";
        _summary = null;
        OnPropertyChanged(nameof(Summary));
        return true;
    }

    public void Replied(LogEntry answer)
    {
        (Partner, answer.Partner) = (answer, this);
        Reply = Options.Duration((answer.Time - Time).TotalSeconds);
    }

    SecsMessage? Read()
    {
        try { return SecsMessage.Parse(Sml); }
        catch (FormatException) { return null; }
    }
}
