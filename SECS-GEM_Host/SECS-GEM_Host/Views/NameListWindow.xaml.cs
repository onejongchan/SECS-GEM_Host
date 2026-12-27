using System.Windows;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host.Views;

public partial class NameListWindow : Window
{
    public NameListWindow(NameListViewModel names)
    {
        InitializeComponent();
        DataContext = names;
        names.Done += () =>
        {
            if (IsVisible) DialogResult = true; // 형식을 읽는 사이에 창을 닫았을 수 있다
        };
    }
}
