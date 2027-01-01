using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host.Views;

/// <summary>맵을 고치거나(ShowDialog, [확인]이면 true) 보는(Show) 창.</summary>
public partial class MapWindow : Window
{
    readonly MapViewModel _map;

    public MapWindow(MapViewModel map)
    {
        InitializeComponent();
        DataContext = _map = map;
        if (map.CanEdit) grid.PaintCommand = map.PaintCommand;
    }

    void Accept(object sender, RoutedEventArgs e)
    {
        Commit(); // 단추를 키보드로 누르면 고치던 칸이 커서를 잃지 않는다
        if (!_map.IsBroken) DialogResult = true;
    }

    void Close(object sender, RoutedEventArgs e) => Close();

    void ZoomIn(object sender, RoutedEventArgs e) => Zoom(1.5);

    void ZoomOut(object sender, RoutedEventArgs e) => Zoom(1 / 1.5);

    void ZoomFit(object sender, RoutedEventArgs e) => Zoom(0);

    void ZoomByWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        Zoom(e.Delta > 0 ? 1.5 : 1 / 1.5);
        e.Handled = true;
    }

    // 가리키던 칸이 그 자리에 남게 한다
    void Zoom(double factor)
    {
        var seen = grid.PointedAt - new Vector(scroller.HorizontalOffset, scroller.VerticalOffset);
        grid.Zoom(factor);
        scroller.UpdateLayout();
        scroller.ScrollToHorizontalOffset(grid.PointedAt.X - seen.X);
        scroller.ScrollToVerticalOffset(grid.PointedAt.Y - seen.Y);
    }

    // 왼쪽의 칸은 떠날 때 반영한다: 5를 50으로 고치는 동안 맵이 5칸으로 줄지 않게. Enter로도 반영한다
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Enter && !e.Handled) Commit();
    }

    static void Commit() => (Keyboard.FocusedElement as TextBox)?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
}
