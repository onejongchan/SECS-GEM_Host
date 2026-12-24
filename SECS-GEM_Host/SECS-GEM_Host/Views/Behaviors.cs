using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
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

/// <summary>칸마다 입력 상자를 둔 표.</summary>
public sealed class EditRowsBehavior : Behavior<DataGrid>
{
    protected override void OnAttached()
    {
        AssociatedObject.LoadingRow += OnLoadingRow;
        AssociatedObject.UnloadingRow += OnUnloadingRow;
    }

    protected override void OnDetaching()
    {
        AssociatedObject.LoadingRow -= OnLoadingRow;
        AssociatedObject.UnloadingRow -= OnUnloadingRow;
    }

    // 표가 아니라 줄에서 받는다: Enter는 표가 먼저 처리한다
    void OnLoadingRow(object? sender, DataGridRowEventArgs e)
    {
        e.Row.PreviewGotKeyboardFocus += Select;
        e.Row.KeyDown += Next;
    }

    void OnUnloadingRow(object? sender, DataGridRowEventArgs e)
    {
        e.Row.PreviewGotKeyboardFocus -= Select;
        e.Row.KeyDown -= Next;
    }

    // 글을 치는 줄이 고른 줄이다: [아래에 추가]와 [항목 삭제]가 그 줄에 한다
    static void Select(object sender, KeyboardFocusChangedEventArgs e) => ((DataGridRow)sender).IsSelected = true;

    // Enter는 아랫줄의 같은 칸으로 간다. 그냥 두면 표가 고른 줄만 옮기고 커서는 이 줄에 남는다
    static void Next(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.OriginalSource is not UIElement box) return;
        e.Handled = true;
        box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Down));
    }
}

/// <summary>목록에 줄이 더해지면 그 줄이 보이게 내려간다 (로그).</summary>
public sealed class NewestLineBehavior : Behavior<ListBox>
{
    protected override void OnAttached() => ((INotifyCollectionChanged)AssociatedObject.Items).CollectionChanged += OnChanged;

    protected override void OnDetaching() => ((INotifyCollectionChanged)AssociatedObject.Items).CollectionChanged -= OnChanged;

    void OnChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add) AssociatedObject.ScrollIntoView(e.NewItems![0]);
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
