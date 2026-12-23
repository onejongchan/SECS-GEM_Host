using System.Windows.Controls;
using System.Windows.Input;

namespace SECS_GEM_Host.Views;

public partial class MessagesView : UserControl
{
    public MessagesView() => InitializeComponent();

    // typing in a row's box selects that row, so [+ 아래에]/[항목 삭제] act on it
    void SelectRow(object sender, KeyboardFocusChangedEventArgs e) => ((ListBoxItem)sender).IsSelected = true;
}
