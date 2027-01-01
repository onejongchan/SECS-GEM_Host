using System.Windows;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host.Views;

public partial class CommLogWindow : Window
{
    public CommLogWindow(CommLogViewModel log)
    {
        InitializeComponent();
        DataContext = log;
    }
}
