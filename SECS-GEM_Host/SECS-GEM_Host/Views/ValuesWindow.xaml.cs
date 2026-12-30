using System.Windows;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host.Views;

public partial class ValuesWindow : Window
{
    public ValuesWindow(ValuesViewModel values)
    {
        InitializeComponent();
        DataContext = values;
        Deactivated += (_, _) => values.Save();
        Closed += (_, _) => values.Leave();
    }
}
