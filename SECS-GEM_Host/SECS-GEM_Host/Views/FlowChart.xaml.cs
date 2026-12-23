using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using log4net;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host.Views;

/// <summary>흐름도. 마우스로 하는 편집(오른쪽 클릭 메뉴, 끌어 놓기)이 어느 단계나 선에 한 것인지 찾아 ScenariosViewModel에 넘긴다.</summary>
public partial class FlowChart : UserControl
{
    static readonly ILog Log = LogManager.GetLogger(typeof(FlowChart));
    ScenariosViewModel _page = null!;
    Point _from;
    object? _pressed; // 누른 단계(ScenarioStep)나 선(FlowPlace): 여기서 조금 움직이면 끌기 시작한다

    public FlowChart()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _page = (ScenariosViewModel)DataContext;
            _page.Flow.FocusWanted += FocusSelected;
        };
        Unloaded += (_, _) => _page.Flow.FocusWanted -= FocusSelected;
    }

    FrameworkElement? SelectedItem => steps.SelectedItem == null ? null : steps.ItemContainerGenerator.ContainerFromItem(steps.SelectedItem) as FrameworkElement;

    // scroll the selected step (e.g. the problem step after a run) into view; after layout, so a re-created node has its container
    void ShowSelected(object sender, SelectionChangedEventArgs e) => Dispatcher.InvokeAsync(
        () => SelectedItem?.BringIntoView(new Rect(-20, -40, SelectedItem.ActualWidth + 40, SelectedItem.ActualHeight + 90)), DispatcherPriority.Loaded); // with its number above and its note below

    void FocusSelected() => Dispatcher.InvokeAsync(() => (SelectedItem ?? steps).Focus(), DispatcherPriority.Loaded);

    FlowNodeViewModel? NodeOf(object source) => (ItemsControl.ContainerFromElement(steps, (DependencyObject)source) as FrameworkElement)?.DataContext as FlowNodeViewModel;

    // 단계 위에서는 그 단계의 메뉴가 열린다. 나머지는 가까운 선이나 빈 곳의 메뉴
    void OpenMenu(object sender, ContextMenuEventArgs e)
    {
        if (!_page.CanEdit) e.Handled = true;
        else if (NodeOf(e.OriginalSource) == null)
        {
            _page.Line = e.CursorLeft < 0 ? null : _page.Flow.LineAt(Mouse.GetPosition(canvas)); // 키보드로 열면 -1
            _page.Flow.MarkPlace(_page.Line);
            if (_page.Line == null) _page.Flow.SelectedNode = null;
        }
    }

    // 고른 명령은 메뉴가 닫힌 뒤에 실행되니 Line은 그대로 둔다
    void CloseMenu(object sender, RoutedEventArgs e) => _page.Flow.MarkPlace(null);

    void ClickBlank(object sender, MouseButtonEventArgs e)
    {
        _page.Flow.SelectedNode = null;
        steps.Focus();
    }

    void Press(object sender, MouseButtonEventArgs e)
    {
        _from = e.GetPosition(canvas);
        _pressed = !_page.CanEdit ? null
            : (e.OriginalSource as FrameworkElement)?.Tag as FlowPlace // 고른 단계의 손잡이
              ?? NodeOf(e.OriginalSource)?.Step
              ?? (object?)_page.Flow.LineAt(_from);
    }

    void Move(object sender, MouseEventArgs e)
    {
        var at = e.GetPosition(canvas);
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _pressed = null;
            canvas.Cursor = _page.CanEdit && NodeOf(e.OriginalSource) == null && _page.Flow.LineAt(at) != null ? Cursors.Hand : null;
        }
        else if (_pressed is { } dragged && IsDrag((at - _from) * _page.Flow.Zoom))
        {
            _pressed = null;
            Drag(this, _page, dragged);
        }
    }

    internal static bool IsDrag(Vector moved) =>
        Math.Abs(moved.X) >= SystemParameters.MinimumHorizontalDragDistance || Math.Abs(moved.Y) >= SystemParameters.MinimumVerticalDragDistance;

    /// <summary>단계나 종류나 선을 끈다. 끄는 것은 뷰모델에 두어 다른 프로그램이나 다른 Host 창에는 놓이지 않는다.</summary>
    internal static void Drag(DependencyObject source, ScenariosViewModel page, object dragged)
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

    void DragOverChart(object sender, DragEventArgs e)
    {
        ScrollAtEdge(e.GetPosition(scroller));
        var at = e.GetPosition(canvas);
        bool ok = false;
        if (_page.Dragged is FlowPlace line)
        {
            var target = _page.Flow.NodeAt(at);
            ok = target != null && target.Step != line.From;
            _page.Flow.MarkLink(line, ok ? target : null, at);
        }
        else if (_page.Dragged != null)
        {
            var place = _page.Flow.PlaceNear(at);
            ok = place != null && _page.CanDrop(place);
            _page.Flow.MarkPlace(ok ? place : null);
        }
        e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    void LeaveChart(object sender, DragEventArgs e) => _page.Flow.MarkPlace(null);

    void DropOnChart(object sender, DragEventArgs e)
    {
        var at = e.GetPosition(canvas);
        if (_page.Dragged is FlowPlace line)
        {
            if (_page.Flow.NodeAt(at) is { } target) _page.Connect(line, target.Step);
        }
        else if (_page.Flow.PlaceNear(at) is { } place) _page.Drop(place);
        e.Handled = true;
    }

    // 끌고 가장자리에 가면 그쪽으로 넘긴다
    void ScrollAtEdge(Point at)
    {
        const double edge = 24, step = 12;
        double Toward(double x, double size) => x < edge ? -step : x > size - edge ? step : 0;
        scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset + Toward(at.X, scroller.ViewportWidth));
        scroller.ScrollToVerticalOffset(scroller.VerticalOffset + Toward(at.Y, scroller.ViewportHeight));
    }
}
