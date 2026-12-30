using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace SECS_GEM_Host.Views;

/// <summary>
/// 수천 줄을 보이는 표. 화면을 읽는 프로그램(원격 지원, Copilot, 자동화 도구 등)이 하나라도 켜져 있으면 DataGrid는 새로 보이는 칸과 고른 칸마다 Windows에 알린다:
/// 5,000줄이면 한 화면을 스크롤하는 데 1초, 모두 고르는 데 14초가 걸렸다. 이 표는 줄마다 한 번만, 그 줄의 글을 모아 알린다. 줄 안의 입력 상자와 체크 상자는 그대로 알린다.
/// </summary>
public sealed class BigTable : DataGrid
{
    public BigTable() => SetResourceReference(StyleProperty, typeof(DataGrid)); // 모양은 다른 표와 같다

    protected override AutomationPeer OnCreateAutomationPeer() => new TablePeer(this);

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        (UIElementAutomationPeer.FromElement(this) as TablePeer)?.TellSelection();
    }

    protected override void OnPreviewGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnPreviewGotKeyboardFocus(e);
        if (e.NewFocus is DataGridCell cell) (UIElementAutomationPeer.FromElement(this) as TablePeer)?.TellFocus(cell);
    }

    sealed class TablePeer : SelectorAutomationPeer
    {
        public TablePeer(BigTable table) : base(table) { }

        protected override ItemAutomationPeer CreateItemAutomationPeer(object item) => new RowPeer(item, this);

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.DataGrid;

        protected override string GetClassNameCore() => nameof(DataGrid);

        public void TellSelection()
        {
            if (((BigTable)Owner).SelectedItems is { Count: 1 } one) FindOrCreateItemAutomationPeer(one[0]!).RaiseAutomationEvent(AutomationEvents.SelectionItemPatternOnElementSelected);
            else RaiseAutomationEvent(AutomationEvents.SelectionPatternOnInvalidated);
        }

        // 칸은 알리지 않으므로 그 칸의 초점은 줄의 것으로 알린다
        public void TellFocus(DataGridCell cell) => CreatePeerForElement(cell).EventsSource = FindOrCreateItemAutomationPeer(cell.DataContext);
    }

    sealed class RowPeer : SelectorItemAutomationPeer, IScrollItemProvider
    {
        readonly BigTable _table;

        public RowPeer(object item, TablePeer table) : base(item, table) => _table = (BigTable)table.Owner;

        DataGridRow? Row => _table.ItemContainerGenerator.ContainerFromItem(Item) as DataGridRow;

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.DataItem;

        protected override string GetClassNameCore() => nameof(DataGridRow);

        // 복사할 때와 같은 글
        protected override string GetNameCore() => string.Join("\t", _table.Columns.Select(column => column.OnCopyingCellClipboardContent(Item)));

        protected override bool IsKeyboardFocusableCore() => true;

        protected override bool HasKeyboardFocusCore() => Row is { IsKeyboardFocusWithin: true };

        public override object? GetPattern(PatternInterface pattern) => pattern == PatternInterface.ScrollItem ? this : base.GetPattern(pattern);

        void IScrollItemProvider.ScrollIntoView() => _table.ScrollIntoView(Item);

        protected override List<AutomationPeer>? GetChildrenCore() => Row is { } row ? Inputs(row).Select(UIElementAutomationPeer.CreatePeerForElement).ToList() : null;

        static IEnumerable<UIElement> Inputs(DependencyObject at)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
            {
                var child = VisualTreeHelper.GetChild(at, i);
                if (child is TextBoxBase or ToggleButton) yield return (UIElement)child;
                else foreach (var input in Inputs(child)) yield return input;
            }
        }
    }
}
