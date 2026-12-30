using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Windows;
using log4net.Appender;
using log4net.Core;
using log4net.Layout;

namespace SECS_GEM_Host.Services;

/// <summary>log4net → 화면 로그. 라이브러리 로그(연결 상태, SEND/RECV SML, 오류)와 앱 로그가 파일과 같은 길로 화면에 나온다. 아주 긴 메시지는 앞부분만 보이고 전체는 파일에 있다.</summary>
public sealed class UiLogAppender : AppenderSkeleton
{
    const int MaxLines = 2000;
    const int MaxRows = 1000; // 한 메시지에서 보이는 줄. SV가 5,000개인 S1F12는 25,000줄이라 그대로 두면 그 자리를 지날 때마다 1초씩 멈춘다

    readonly ConcurrentQueue<string> _waiting = new();
    int _isPosted;

    public UiLogAppender() => Layout = new PatternLayout("%date{HH:mm:ss.fff} %message%newline%exception");

    public ObservableCollection<string> Lines { get; } = new();

    // 라이브러리는 소켓 스레드에서 로그를 남긴다: 바인딩된 컬렉션은 UI 스레드에서 바꾼다. 값을 수천 개 읽으면 메시지가 한꺼번에 수백 개 온다: 0.1초씩 모아서 보인다
    protected override void Append(LoggingEvent loggingEvent)
    {
        _waiting.Enqueue(Shorten(RenderLoggingEvent(loggingEvent).TrimEnd()));
        if (Interlocked.Exchange(ref _isPosted, 1) == 0) Task.Delay(100).ContinueWith(_ => Ui.Post(Show), TaskScheduler.Default);
    }

    void Show()
    {
        Interlocked.Exchange(ref _isPosted, 0);
        while (_waiting.TryDequeue(out var line)) Lines.Add(line);
        while (Lines.Count > MaxLines) Lines.RemoveAt(0);
    }

    static string Shorten(string text)
    {
        int end = 0;
        for (int row = 0; row < MaxRows; row++)
            if ((end = text.IndexOf('\n', end) + 1) == 0) return text;
        return $"{text[..end]}... 뒤의 {text.Skip(end).Count(c => c == '\n') + 1:N0}줄은 로그 파일에 있음";
    }
}
