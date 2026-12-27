using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using SECS_GEM_Host.ViewModels;
using SECS_GEM_Host.Views;

namespace SECS_GEM_Host.Services;

public enum Page
{
    Scenarios,
    Jobs,
    Lines,
    Messages,
    History,
    ManualSend,
    VidQuery,
    Settings,
}

/// <summary>위쪽 탭의 지금 화면. 다른 화면으로 보내야 하는 뷰모델이 바꾼다 (예: 실행 이력 → 시나리오 실행 화면).</summary>
public sealed partial class Navigator : ObservableObject
{
    [ObservableProperty] Page current;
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

    /// <summary>장비가 알려 준 목록에서 표에 넣을 것을 고르는 창. [넣기]를 눌렀으면 true.</summary>
    bool Choose(NameListViewModel names);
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

    public bool Choose(NameListViewModel names) => new NameListWindow(names) { Owner = Owner }.ShowDialog() == true;

    static Window Owner => Application.Current.MainWindow;
}

public static class Ui
{
    /// <summary>라이브러리 이벤트는 백그라운드 스레드에서 온다: 바인딩된 값은 UI 스레드에서 바꾼다.</summary>
    public static void Post(Action action) => Application.Current?.Dispatcher.InvokeAsync(action);
}
