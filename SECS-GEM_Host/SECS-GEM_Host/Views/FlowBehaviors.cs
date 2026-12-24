using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using log4net;
using Microsoft.Xaml.Behaviors;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host.Views;

// 흐름도의 동작. 마우스로 한 것이 어느 단계나 선에 한 것인지 찾아 ScenariosViewModel(Page)에 넘긴다

/// <summary>흐름도로 끌기: 단계, 선, 고른 단계의 손잡이, [단계 추가]의 단추. 조금 움직이면 끌기 시작하고, 움직이지 않고 떼면 보통 클릭이다.</summary>
public sealed class FlowDragBehavior : Behavior<FrameworkElement>
{
    static readonly ILog Log = LogManager.GetLogger(typeof(FlowDragBehavior));

    public static readonly DependencyProperty PageProperty = DependencyProperty.Register(nameof(Page), typeof(ScenariosViewModel), typeof(FlowDragBehavior));

    Point _from;
    object? _pressed;

    public ScenariosViewModel? Page { get => (ScenariosViewModel?)GetValue(PageProperty); set => SetValue(PageProperty, value); }

    protected override void OnAttached()
    {
        AssociatedObject.PreviewMouseLeftButtonDown += Press;
        AssociatedObject.PreviewMouseMove += Move;
    }

    protected override void OnDetaching()
    {
        AssociatedObject.PreviewMouseLeftButtonDown -= Press;
        AssociatedObject.PreviewMouseMove -= Move;
    }

    void Press(object sender, MouseButtonEventArgs e)
    {
        _from = e.GetPosition(null);
        _pressed = Under(e);
    }

    void Move(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _pressed = null;
            AssociatedObject.Cursor = Under(e) is FlowPlace ? Cursors.Hand : null;
            return;
        }
        var moved = e.GetPosition(null) - _from;
        bool far = Math.Abs(moved.X) >= SystemParameters.MinimumHorizontalDragDistance || Math.Abs(moved.Y) >= SystemParameters.MinimumVerticalDragDistance;
        if (!far || _pressed is not { } dragged || Page is not { } page) return;
        _pressed = null;
        Drag(AssociatedObject, page, dragged);
    }

    // 마우스 아래에 있는 끌 것: 단계(ScenarioStep), 선(FlowPlace), 새로 넣을 종류(StepKind)
    object? Under(MouseEventArgs e)
    {
        if (Page is not { CanEdit: true } page || e.OriginalSource is not FrameworkElement source) return null;
        if (source.Tag is FlowPlace handle) return handle; // 고른 단계의 손잡이
        return source.DataContext switch
        {
            PaletteItem item => item.Value,
            FlowNodeViewModel node => node.Step,
            FlowViewModel or FlowEdgeViewModel => page.Flow.LineAt(e.GetPosition(AssociatedObject)),
            _ => null,
        };
    }

    // 끄는 것은 뷰모델에 두어 다른 프로그램이나 다른 Host 창에는 놓이지 않는다
    static void Drag(DependencyObject source, ScenariosViewModel page, object dragged)
    {
        page.Dragged = dragged;
        try { DragDrop.DoDragDrop(source, new DataObject(nameof(FlowChart), ""), DragDropEffects.Move); }
        catch (COMException ex) { Log.Warn("Drag not started", ex); } // Windows는 끌기를 한 번에 하나만 받는다. 오류 창을 띄울 일은 아니다: 다시 끌면 된다
        finally
        {
            page.Dragged = null;
            page.Flow.MarkPlace(null);
        }
    }
}

/// <summary>흐름도에 놓기: 놓일 자리나 이을 단계를 파랗게 보이고, 끌고 가장자리에 가면 그쪽으로 넘긴다. 흐름도를 담은 ScrollViewer에 붙인다.</summary>
public sealed class FlowDropBehavior : Behavior<ScrollViewer>
{
    public static readonly DependencyProperty PageProperty = DependencyProperty.Register(nameof(Page), typeof(ScenariosViewModel), typeof(FlowDropBehavior));

    public ScenariosViewModel? Page { get => (ScenariosViewModel?)GetValue(PageProperty); set => SetValue(PageProperty, value); }

    protected override void OnAttached()
    {
        AssociatedObject.AllowDrop = true;
        AssociatedObject.DragEnter += Over;
        AssociatedObject.DragOver += Over;
        AssociatedObject.DragLeave += Leave;
        AssociatedObject.Drop += Drop;
    }

    protected override void OnDetaching()
    {
        AssociatedObject.AllowDrop = false;
        AssociatedObject.DragEnter -= Over;
        AssociatedObject.DragOver -= Over;
        AssociatedObject.DragLeave -= Leave;
        AssociatedObject.Drop -= Drop;
    }

    void Over(object sender, DragEventArgs e)
    {
        if (Page is not { } page) return;
        ScrollAtEdge(e.GetPosition(AssociatedObject));
        var at = e.GetPosition((UIElement)AssociatedObject.Content);
        bool ok = false;
        if (page.Dragged is FlowPlace line)
        {
            var target = page.Flow.NodeAt(at);
            ok = target != null && target.Step != line.From;
            page.Flow.MarkLink(line, ok ? target : null, at);
        }
        else if (page.Dragged != null)
        {
            var place = page.Flow.PlaceNear(at);
            ok = place != null && page.CanDrop(place);
            page.Flow.MarkPlace(ok ? place : null);
        }
        e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    void Leave(object sender, DragEventArgs e) => Page?.Flow.MarkPlace(null);

    void Drop(object sender, DragEventArgs e)
    {
        if (Page is not { } page) return;
        var at = e.GetPosition((UIElement)AssociatedObject.Content);
        if (page.Dragged is FlowPlace line)
        {
            if (page.Flow.NodeAt(at) is { } target) page.Connect(line, target.Step);
        }
        else if (page.Flow.PlaceNear(at) is { } place) page.Drop(place);
        e.Handled = true;
    }

    void ScrollAtEdge(Point at)
    {
        const double edge = 24, step = 12;
        double Toward(double x, double size) => x < edge ? -step : x > size - edge ? step : 0;
        AssociatedObject.ScrollToHorizontalOffset(AssociatedObject.HorizontalOffset + Toward(at.X, AssociatedObject.ViewportWidth));
        AssociatedObject.ScrollToVerticalOffset(AssociatedObject.VerticalOffset + Toward(at.Y, AssociatedObject.ViewportHeight));
    }
}

/// <summary>흐름도의 선이나 빈 곳 누르기: 왼쪽이면 고른 단계를 풀고, 오른쪽이면 누른 선을 Line에 두고 메뉴를 연다. 흐름도와 그 메뉴를 담은 ScrollViewer에 붙인다.</summary>
public sealed class FlowClickBehavior : Behavior<ScrollViewer>
{
    public static readonly DependencyProperty PageProperty = DependencyProperty.Register(nameof(Page), typeof(ScenariosViewModel), typeof(FlowClickBehavior));

    public ScenariosViewModel? Page { get => (ScenariosViewModel?)GetValue(PageProperty); set => SetValue(PageProperty, value); }

    protected override void OnAttached()
    {
        AssociatedObject.MouseLeftButtonDown += Clear;
        AssociatedObject.ContextMenuOpening += OpenMenu;
        AssociatedObject.ContextMenuClosing += CloseMenu;
    }

    protected override void OnDetaching()
    {
        AssociatedObject.MouseLeftButtonDown -= Clear;
        AssociatedObject.ContextMenuOpening -= OpenMenu;
        AssociatedObject.ContextMenuClosing -= CloseMenu;
    }

    void Clear(object sender, MouseButtonEventArgs e)
    {
        if (Page is not { Flow: var flow }) return;
        flow.SelectedNode = null;
        flow.Focus();
    }

    // 단계 위에서는 그 단계의 메뉴가 열린다. 나머지는 가까운 선이나 빈 곳의 메뉴
    void OpenMenu(object sender, ContextMenuEventArgs e)
    {
        if (Page is not { CanEdit: true } page) e.Handled = true;
        else if (e.OriginalSource is not FrameworkElement { DataContext: FlowNodeViewModel })
        {
            page.Line = e.CursorLeft < 0 ? null : page.Flow.LineAt(Mouse.GetPosition((UIElement)AssociatedObject.Content)); // 키보드로 열면 -1
            page.Flow.MarkPlace(page.Line);
            if (page.Line == null) page.Flow.SelectedNode = null;
        }
    }

    // 단계의 메뉴가 닫힌 것도 여기로 온다. 메뉴는 서서히 닫혀 그새 선의 메뉴가 열렸을 수 있으니, 이 흐름도의 메뉴일 때만 파란 선을 지운다.
    // 고른 명령은 메뉴가 닫힌 뒤에 실행되니 Line은 그대로 둔다
    void CloseMenu(object sender, ContextMenuEventArgs e)
    {
        if (e.OriginalSource == sender) Page?.Flow.MarkPlace(null);
    }
}

/// <summary>고른 단계가 보이게 스크롤하고, 뷰모델이 달라고 하면(FocusWanted) 고른 단계나 흐름도에 키보드 초점을 준다. 단계의 ListBox에 붙인다.</summary>
public sealed class SelectedStepBehavior : Behavior<ListBox>
{
    public static readonly DependencyProperty FlowProperty = DependencyProperty.Register(
        nameof(Flow), typeof(FlowViewModel), typeof(SelectedStepBehavior), new PropertyMetadata(OnFlowChanged));

    public FlowViewModel? Flow { get => (FlowViewModel?)GetValue(FlowProperty); set => SetValue(FlowProperty, value); }

    FrameworkElement? Selected => AssociatedObject.SelectedItem == null ? null : AssociatedObject.ItemContainerGenerator.ContainerFromItem(AssociatedObject.SelectedItem) as FrameworkElement;

    protected override void OnAttached() => AssociatedObject.SelectionChanged += OnSelectionChanged;

    protected override void OnDetaching() => AssociatedObject.SelectionChanged -= OnSelectionChanged;

    // 화면은 탭을 바꿀 때마다 새로 만들고 뷰모델은 앱이 끝날 때까지 하나다. 없어진 화면은 바인딩이 null이 되어 여기서 떨어진다
    static void OnFlowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var behavior = (SelectedStepBehavior)d;
        if (e.OldValue is FlowViewModel left) left.FocusWanted -= behavior.Focus;
        if (e.NewValue is FlowViewModel flow) flow.FocusWanted += behavior.Focus;
    }

    void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => Later(() =>
    {
        if (Selected is { } item) item.BringIntoView(new Rect(-20, -40, item.ActualWidth + 40, item.ActualHeight + 90)); // 위의 번호와 아래의 글까지
    });

    void Focus() => Later(() => (Selected ?? AssociatedObject).Focus());

    void Later(Action action) => Dispatcher.InvokeAsync(action, DispatcherPriority.Loaded); // 배치한 뒤라야 새로 만든 단계에 자리가 있다
}
