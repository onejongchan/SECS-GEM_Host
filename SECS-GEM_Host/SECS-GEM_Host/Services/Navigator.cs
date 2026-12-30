using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using SECS_GEM_Host.ViewModels;
using SECS_GEM_Host.Views;

namespace SECS_GEM_Host.Services;

public enum Page
{
    Scenarios,
    Suites,
    Jobs,
    Lines,
    Messages,
    History,
    ManualSend,
    IdList,
    Settings,
}

/// <summary>위쪽 탭의 지금 화면. 다른 화면으로 보내야 하는 뷰모델이 바꾼다 (예: 실행 이력 → 시나리오 실행 화면).</summary>
public sealed partial class Navigator : ObservableObject
{
    [ObservableProperty] Page current;

    /// <summary>다른 프로젝트를 연다: 지금 창에서 하던 일을 마무리하고 그 프로젝트의 창으로 바꾼다. App이 넣어 둔다.</summary>
    public Func<string, Task> OpenProjectAsync { get; set; } = _ => Task.CompletedTask;
}

/// <summary>확인·알림 창. 뷰모델은 이 인터페이스만 안다.</summary>
public interface IDialogs
{
    void Info(string text);

    bool Confirm(string text);

    /// <summary>예 = true, 아니요 = false, 취소 = null.</summary>
    bool? YesNoCancel(string text);

    /// <summary>저장할 파일 경로. 취소하면 null.</summary>
    string? SaveFile(string fileName, string filter);

    /// <summary>열 파일 경로. folder부터 고른다. 취소하면 null.</summary>
    string? OpenFile(string filter, string folder);

    /// <summary>열 파일 경로들 (여러 개 고를 수 있다). 취소하면 빈 목록.</summary>
    IReadOnlyList<string> OpenFiles(string filter, string folder);

    /// <summary>장비가 알려 준 목록에서 표에 넣을 것을 고르는 창. [넣기]를 눌렀으면 true.</summary>
    bool Choose(NameListViewModel names);

    /// <summary>통신 로그에서 시나리오로 만들 메시지를 고르는 창. [만들기]를 눌렀으면 true.</summary>
    bool Choose(LogViewModel log);

    /// <summary>"SV, EC 여러 개 확인" 창을 연다. 다른 창과 함께 쓰는 창이라 닫기를 기다리지 않는다. 열려 있으면 그 창을 앞으로 가져온다.</summary>
    void Show(ValuesViewModel values);
}

public sealed class Dialogs : IDialogs
{
    const string Title = "SECS/GEM Host";

    public void Info(string text) => MessageBox.Show(Owner, text, Title, MessageBoxButton.OK, MessageBoxImage.Information);

    public bool Confirm(string text) => MessageBox.Show(Owner, text, Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    public bool? YesNoCancel(string text) => MessageBox.Show(Owner, text, Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
    {
        MessageBoxResult.Yes => true,
        MessageBoxResult.No => false,
        _ => null,
    };

    public string? SaveFile(string fileName, string filter)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = fileName, Filter = filter };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public string? OpenFile(string filter, string folder)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = filter, InitialDirectory = folder };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public IReadOnlyList<string> OpenFiles(string filter, string folder)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = filter, InitialDirectory = folder, Multiselect = true };
        return dialog.ShowDialog(Owner) == true ? dialog.FileNames : Array.Empty<string>();
    }

    public bool Choose(NameListViewModel names) => new NameListWindow(names) { Owner = Owner }.ShowDialog() == true;

    public bool Choose(LogViewModel log) => new LogWindow(log) { Owner = Owner }.ShowDialog() == true;

    public void Show(ValuesViewModel values)
    {
        var main = Application.Current.MainWindow;
        if (main.OwnedWindows.OfType<ValuesWindow>().FirstOrDefault() is not { } window) new ValuesWindow(values) { Owner = main }.Show();
        else
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }
    }

    // 일하던 창 앞에 뜨게
    static Window Owner => Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? Application.Current.MainWindow;
}

public static class Ui
{
    /// <summary>라이브러리 이벤트는 백그라운드 스레드에서 온다: 바인딩된 값은 UI 스레드에서 바꾼다.</summary>
    public static void Post(Action action) => Application.Current?.Dispatcher.InvokeAsync(action);
}
