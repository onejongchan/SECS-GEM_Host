using System.Windows;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host
{
    public partial class MainWindow : Window
    {
        public MainWindow(MainViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}
