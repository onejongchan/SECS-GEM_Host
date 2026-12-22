using System.Collections.ObjectModel;
using System.Windows;
using log4net.Appender;
using log4net.Core;
using log4net.Layout;

namespace SECS_GEM_Host.Services;

/// <summary>log4net → 화면 로그. 라이브러리 로그(연결 상태, SEND/RECV SML, 오류)와 앱 로그가 파일과 같은 길로 화면에 나온다.</summary>
public sealed class UiLogAppender : AppenderSkeleton
{
    const int MaxLines = 2000;

    public UiLogAppender() => Layout = new PatternLayout("%date{HH:mm:ss.fff} %message%newline%exception");

    public ObservableCollection<string> Lines { get; } = new();

    // 라이브러리는 소켓 스레드에서 로그를 남긴다: 바인딩된 컬렉션은 UI 스레드에서 바꾼다
    protected override void Append(LoggingEvent loggingEvent)
    {
        var line = RenderLoggingEvent(loggingEvent).TrimEnd();
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            Lines.Add(line);
            if (Lines.Count > MaxLines) Lines.RemoveAt(0);
        });
    }
}
