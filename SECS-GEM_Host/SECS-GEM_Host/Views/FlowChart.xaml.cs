using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SECS_GEM_Host.Views;

public partial class FlowChart : UserControl
{
    public FlowChart() => InitializeComponent();

    // scroll the selected step (e.g. the problem step after a run) into view; after layout, so a re-created node has its container
    void ShowSelected(object sender, SelectionChangedEventArgs e)
    {
        var list = (ListBox)sender;
        Dispatcher.InvokeAsync(() =>
        {
            if (list.SelectedItem != null && list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) is FrameworkElement node)
                node.BringIntoView(new Rect(-20, -40, node.ActualWidth + 40, node.ActualHeight + 90)); // with its number above and its note below
        }, DispatcherPriority.Loaded);
    }
}
