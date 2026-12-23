using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host.Views;

public partial class ScenariosView : UserControl
{
    Point _from;
    PaletteItem? _kind;

    public ScenariosView() => InitializeComponent();

    // [단계 추가]의 단추를 흐름도로 끈다. 움직이지 않고 떼면 보통 단추로 눌린다
    void PressKind(object sender, MouseButtonEventArgs e)
    {
        _from = e.GetPosition(this);
        _kind = (e.OriginalSource as FrameworkElement)?.DataContext as PaletteItem;
    }

    void DragKind(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _kind is not { } kind || !FlowChart.IsDrag(e.GetPosition(this) - _from)) return;
        _kind = null;
        FlowChart.Drag(this, (ScenariosViewModel)DataContext, kind.Value);
    }
}
