using System.Collections.Specialized;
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

            // view-only behaviour: keep the newest log line in view
            ((INotifyCollectionChanged)LogList.Items).CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Add) LogList.ScrollIntoView(e.NewItems![0]);
            };
        }
    }
}
