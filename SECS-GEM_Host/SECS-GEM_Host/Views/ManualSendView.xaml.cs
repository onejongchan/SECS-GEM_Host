using System.Collections.Specialized;
using System.Windows.Controls;

namespace SECS_GEM_Host.Views;

public partial class ManualSendView : UserControl
{
    public ManualSendView()
    {
        InitializeComponent();

        // view-only behaviour: keep the newest log line in view
        ((INotifyCollectionChanged)LogList.Items).CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add) LogList.ScrollIntoView(e.NewItems![0]);
        };
    }
}
