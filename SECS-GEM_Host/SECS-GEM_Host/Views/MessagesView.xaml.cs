using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SECS_GEM_Host.Views;

public partial class MessagesView : UserControl
{
    public MessagesView() => InitializeComponent();

    // typing in a row's box selects that row, so [아래에 추가]/[항목 삭제] act on it
    void SelectRow(object sender, KeyboardFocusChangedEventArgs e) => ((DataGridRow)sender).IsSelected = true;

    // Enter goes to the box below; left alone, the grid moves its selection while the caret stays in this row
    void NextRow(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.OriginalSource is not UIElement box) return;
        e.Handled = true;
        box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Down));
    }
}
