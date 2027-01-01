using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Xaml.Behaviors;

namespace SECS_GEM_Host.Views;

// 화면의 동작. XAML의 <i:Interaction.Behaviors>에 붙인다. 흐름도의 것은 FlowBehaviors.cs에 있다

/// <summary>
/// Ctrl+Z, Ctrl+Y: 글을 치던 칸이 먼저 쓰고, 그 칸에 되돌릴 글이 없으면 Undo와 Redo 명령으로 간다.
/// KeyBinding으로는 안 된다: 글 상자는 되돌릴 글이 없어도 이 키를 가져간다.
/// </summary>
public sealed class UndoKeysBehavior : Behavior<UIElement>
{
    public static readonly DependencyProperty UndoProperty = DependencyProperty.Register(nameof(Undo), typeof(ICommand), typeof(UndoKeysBehavior));

    public static readonly DependencyProperty RedoProperty = DependencyProperty.Register(nameof(Redo), typeof(ICommand), typeof(UndoKeysBehavior));

    public ICommand? Undo { get => (ICommand?)GetValue(UndoProperty); set => SetValue(UndoProperty, value); }

    public ICommand? Redo { get => (ICommand?)GetValue(RedoProperty); set => SetValue(RedoProperty, value); }

    protected override void OnAttached() => AssociatedObject.PreviewKeyDown += OnKey;

    protected override void OnDetaching() => AssociatedObject.PreviewKeyDown -= OnKey;

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.KeyboardDevice.Modifiers != ModifierKeys.Control) return;
        var box = e.OriginalSource as TextBoxBase;
        var command = (e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key) switch // 한글 입력 중이면 ImeProcessed로 온다
        {
            Key.Z when box is not { CanUndo: true } => Undo,
            Key.Y when box is not { CanRedo: true } => Redo,
            _ => null,
        };
        if (command == null) return;
        command.Execute(null);
        e.Handled = true;
    }
}

/// <summary>고른 줄이 보이게 내려간다. 줄을 화면이 고르는 표에 쓴다 (실행 중인 줄, 새로 넣은 줄).</summary>
public sealed class ShowSelectedBehavior : Behavior<DataGrid>
{
    protected override void OnAttached() => AssociatedObject.SelectionChanged += Show;

    protected override void OnDetaching() => AssociatedObject.SelectionChanged -= Show;

    // 칸 안의 콤보 상자가 고른 것도 이 이벤트로 온다. 여러 줄을 고르는 동안에는 첫 줄로 돌아가지 않는다
    internal static void Show(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource is DataGrid { SelectedItems.Count: 1, SelectedItem: { } row } grid) grid.ScrollIntoView(row);
    }
}

/// <summary>오른쪽 클릭한 줄을 고른다: 표는 목록 상자와 달리 고르지 않아서 메뉴가 엉뚱한 줄에 듣는다. 이미 고른 줄에서는 여러 줄을 그대로 둔다.</summary>
public sealed class RightClickRowBehavior : Behavior<DataGrid>
{
    protected override void OnAttached() => AssociatedObject.PreviewMouseRightButtonDown += Select;

    protected override void OnDetaching() => AssociatedObject.PreviewMouseRightButtonDown -= Select;

    static void Select(object sender, MouseButtonEventArgs e)
    {
        var grid = (DataGrid)sender;
        if (ItemsControl.ContainerFromElement(grid, (DependencyObject)e.OriginalSource) is DataGridRow { IsSelected: false } row) grid.SelectedItem = row.Item;
    }
}

/// <summary>칸마다 입력 상자를 둔 표. 다른 표나 화면에서 고른 줄도 보이게 한다.</summary>
public sealed class EditRowsBehavior : Behavior<DataGrid>
{
    protected override void OnAttached()
    {
        AssociatedObject.LoadingRow += OnLoadingRow;
        AssociatedObject.UnloadingRow += OnUnloadingRow;
        AssociatedObject.SelectionChanged += ShowSelectedBehavior.Show;
    }

    protected override void OnDetaching()
    {
        AssociatedObject.LoadingRow -= OnLoadingRow;
        AssociatedObject.UnloadingRow -= OnUnloadingRow;
        AssociatedObject.SelectionChanged -= ShowSelectedBehavior.Show;
    }

    // 표가 아니라 줄에서 받는다: Enter는 표가 먼저 처리한다
    void OnLoadingRow(object? sender, DataGridRowEventArgs e)
    {
        e.Row.PreviewGotKeyboardFocus += Select;
        e.Row.PreviewKeyDown += Commit;
        e.Row.KeyDown += Next;
    }

    void OnUnloadingRow(object? sender, DataGridRowEventArgs e)
    {
        e.Row.PreviewGotKeyboardFocus -= Select;
        e.Row.PreviewKeyDown -= Commit;
        e.Row.KeyDown -= Next;
    }

    // 글을 치는 줄이 고른 줄이다: [아래에 추가]와 [항목 삭제]가 그 줄에 한다. 입력 상자가 아닌 칸을 누를 때는 표가 고른다 (Ctrl, Shift로 여러 줄)
    static void Select(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is DataGridCell) return;
        var row = (DataGridRow)sender;
        ItemsControl.ItemsControlFromItemContainer(row)?.SetCurrentValue(Selector.SelectedItemProperty, row.Item); // 여러 줄을 고르는 표에서도 이 줄만
    }

    // Ctrl+S로는 칸을 떠나지 않는다: 떠날 때 반영하는 칸(번호)을 저장하기 전에 반영한다
    static void Commit(object sender, KeyEventArgs e)
    {
        if (e.KeyboardDevice.Modifiers == ModifierKeys.Control && (e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key) == Key.S && e.OriginalSource is TextBox box)
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }

    // Enter는 아랫줄의 같은 칸으로 간다. 그냥 두면 표가 고른 줄만 옮기고 커서는 이 줄에 남는다
    static void Next(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.OriginalSource is not UIElement box) return;
        e.Handled = true;
        box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Down));
    }
}

/// <summary>
/// 줄마다 체크 상자가 있는 표: 여러 줄을 고르고 그중 한 줄의 체크 상자를 누르거나 스페이스를 치면 고른 줄을 함께 바꾼다 (Windows의 목록과 같다).
/// Command에는 고른 줄들을 누른 줄부터 준다. 마우스는 표보다 먼저 받는다: 표는 체크 상자를 눌러도 선택을 그 줄 하나로 줄인다.
/// </summary>
public sealed class CheckRowsBehavior : Behavior<DataGrid>
{
    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(nameof(Command), typeof(ICommand), typeof(CheckRowsBehavior));

    public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

    protected override void OnAttached()
    {
        AssociatedObject.PreviewMouseLeftButtonDown += OnMouse;
        AssociatedObject.PreviewKeyDown += OnKey;
    }

    protected override void OnDetaching()
    {
        AssociatedObject.PreviewMouseLeftButtonDown -= OnMouse;
        AssociatedObject.PreviewKeyDown -= OnKey;
    }

    void OnMouse(object sender, MouseButtonEventArgs e)
    {
        var at = e.OriginalSource as Visual;
        while (at is not (null or CheckBox or DataGridRow)) at = VisualTreeHelper.GetParent(at) as Visual;
        if (at is CheckBox { DataContext: var row } && AssociatedObject.SelectedItems.Count > 1 && AssociatedObject.SelectedItems.Contains(row)) Check(row, e);
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && ItemsControl.ContainerFromElement(AssociatedObject, (DependencyObject)e.OriginalSource) is DataGridRow { Item: var row }) Check(row, e);
        // 표는 고른 칸마다 UI 자동화에 알린다: 5만 줄을 모두 고르면 20초 넘게 멈춘다. 그만큼을 한꺼번에 바꾸는 일은 머리글의 체크 상자로 한다
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && AssociatedObject.Items.Count > 2000) e.Handled = true;
    }

    void Check(object row, RoutedEventArgs e)
    {
        var others = AssociatedObject.SelectedItems.Contains(row) ? AssociatedObject.SelectedItems.Cast<object>().Where(other => other != row) : Enumerable.Empty<object>();
        Command?.Execute(others.Prepend(row).ToList());
        e.Handled = true;
    }
}

/// <summary>여러 칸이나 여러 줄을 붙여 넣으면 글로 넣지 않고 Command에 준다. 여러 줄을 적는 글 상자는 줄이 여럿이어도 한 칸씩이면 그대로 붙인다.</summary>
public sealed class PasteTableBehavior : Behavior<TextBox>
{
    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(nameof(Command), typeof(ICommand), typeof(PasteTableBehavior));

    public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

    protected override void OnAttached() => DataObject.AddPastingHandler(AssociatedObject, OnPasting);

    protected override void OnDetaching() => DataObject.RemovePastingHandler(AssociatedObject, OnPasting);

    void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (e.SourceDataObject.GetData(DataFormats.UnicodeText) is not string text) return;
        if (!text.Contains('\t') && (AssociatedObject.AcceptsReturn || !text.TrimEnd('\r', '\n').Contains('\n'))) return; // 엑셀은 한 칸에도 줄바꿈을 붙인다
        e.CancelCommand();
        Command?.Execute(text);
    }
}

/// <summary>표가 끝을 보고 있으면 새 줄을 따라 내려간다 (통신 로그). 위로 올려서 읽는 중이면 그대로 둔다.</summary>
public sealed class FollowEndBehavior : Behavior<DataGrid>
{
    public static readonly DependencyProperty IsFollowingProperty = DependencyProperty.Register(nameof(IsFollowing), typeof(bool), typeof(FollowEndBehavior),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((FollowEndBehavior)d).GoToEnd()));

    ScrollViewer? _scroller;
    int _gone; // 보던 줄 위에서 지워진 줄

    /// <summary>따라 내려가는 중인가. 뷰모델의 값에 묶으면 체크 상자로도 켜고 끄고, 뷰모델이 고른 줄까지 새 줄로 옮긴다.</summary>
    public bool IsFollowing { get => (bool)GetValue(IsFollowingProperty); set => SetValue(IsFollowingProperty, value); }

    bool IsBound => BindingOperations.IsDataBound(this, IsFollowingProperty);

    protected override void OnAttached()
    {
        ((INotifyCollectionChanged)AssociatedObject.Items).CollectionChanged += OnItems;
        AssociatedObject.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScroll));
    }

    protected override void OnDetaching()
    {
        ((INotifyCollectionChanged)AssociatedObject.Items).CollectionChanged -= OnItems;
        AssociatedObject.RemoveHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScroll));
    }

    void OnItems(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // 다른 실행이나 다른 Lot의 로그로 바뀌면 다시 끝부터 본다. 묶었으면 줄을 거를 때 어디를 볼지는 뷰모델이 정한다
        if (e.Action == NotifyCollectionChangedAction.Reset && !IsBound) IsFollowing = true;
        // 위에서 오래된 줄이 지워지면 그만큼 올려서, 읽던 줄을 그 자리에 둔다
        if (e.Action != NotifyCollectionChangedAction.Remove || IsFollowing || _scroller == null || e.OldStartingIndex >= _scroller.VerticalOffset - _gone || _gone++ > 0) return;
        Dispatcher.InvokeAsync(() =>
        {
            _scroller.ScrollToVerticalOffset(_scroller.VerticalOffset - _gone);
            _gone = 0;
        }, DispatcherPriority.Normal);
    }

    void OnScroll(object sender, ScrollChangedEventArgs e)
    {
        _scroller = (ScrollViewer)e.OriginalSource;
        bool isResized = e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0;
        bool isRaised = e.VerticalChange < 0 && e.ExtentHeightChange >= 0 && e.ViewportHeightChange == 0; // 줄이 더해지는 바로 그때 위로 올려도
        if (isRaised || !isResized && e.VerticalChange != 0) IsFollowing = _scroller.VerticalOffset >= _scroller.ScrollableHeight - 1 && !(IsBound && IsReading());
        else if (isResized) GoToEnd();
    }

    // 끝까지 내려도 고른 줄이 아직 보이면 그 줄을 읽는 중이다
    bool IsReading() => AssociatedObject.Items is var items && items.IndexOf(AssociatedObject.SelectedItem) is var at && at >= _scroller!.VerticalOffset && at < items.Count - 1;

    void GoToEnd()
    {
        if (IsFollowing && _scroller != null) Dispatcher.InvokeAsync(_scroller.ScrollToEnd, DispatcherPriority.Loaded); // 줄이 다 만들어진 뒤에: 만들다 만 줄은 바인딩 오류를 남긴다
    }
}

/// <summary>표에 열을 더한다: 줄의 Cells[i]를 보이는 열을 제목마다 하나씩. 단계나 장비가 장비 구성에 따라 달라서 XAML에 적어 둘 수 없다.</summary>
public sealed class ColumnsBehavior : Behavior<DataGrid>
{
    public static readonly DependencyProperty HeadersProperty = DependencyProperty.Register(nameof(Headers), typeof(IReadOnlyList<object>), typeof(ColumnsBehavior),
        new PropertyMetadata(null, (d, _) => ((ColumnsBehavior)d).Build()));

    readonly List<DataGridColumn> _added = new();

    public IReadOnlyList<object>? Headers { get => (IReadOnlyList<object>?)GetValue(HeadersProperty); set => SetValue(HeadersProperty, value); }

    /// <summary>열 제목의 모양. 없으면 글자 그대로.</summary>
    public DataTemplate? HeaderTemplate { get; set; }

    /// <summary>한 칸의 모양. 없으면 글자 그대로.</summary>
    public DataTemplate? CellTemplate { get; set; }

    /// <summary>몇 번째 열 앞에 넣을지. 없으면 맨 뒤.</summary>
    public int? Before { get; set; }

    public DataGridLength Width { get; set; } = new(1, DataGridLengthUnitType.Star);

    public double MinWidth { get; set; }

    protected override void OnAttached() => Build();

    void Build()
    {
        if (AssociatedObject is not { Columns: var columns }) return;
        foreach (var column in _added) columns.Remove(column);
        _added.Clear();
        for (int i = 0; i < Headers?.Count; i++)
        {
            var column = new CellColumn(i) { Header = Headers[i], HeaderTemplate = HeaderTemplate, CellTemplate = CellTemplate, Width = Width, MinWidth = MinWidth };
            _added.Add(column);
            columns.Insert(Before + i ?? columns.Count, column);
        }
    }

    sealed class CellColumn : DataGridTemplateColumn
    {
        readonly int _index;

        public CellColumn(int index) => _index = index;

        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
        {
            var content = new ContentPresenter { ContentTemplate = CellTemplate };
            content.SetBinding(ContentPresenter.ContentProperty, new Binding($"Cells[{_index}]"));
            return content;
        }
    }
}

/// <summary>마우스 휠을 담은 창으로 넘긴다: DataGrid는 스크롤할 것이 없어도 휠을 먹는다.</summary>
public sealed class WheelToParentBehavior : Behavior<FrameworkElement>
{
    protected override void OnAttached() => AssociatedObject.PreviewMouseWheel += OnWheel;

    protected override void OnDetaching() => AssociatedObject.PreviewMouseWheel -= OnWheel;

    void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (AssociatedObject.Parent is not UIElement panel) return;
        e.Handled = true;
        panel.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent });
    }
}
