using System.Windows;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host.Views;

public partial class LogWindow : Window
{
    public LogWindow(LogViewModel log)
    {
        InitializeComponent();
        DataContext = log;
        log.Done += () => DialogResult = true;
    }
}
