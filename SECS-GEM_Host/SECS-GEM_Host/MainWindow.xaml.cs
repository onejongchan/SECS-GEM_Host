using System.ComponentModel;
using System.Windows;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host
{
    public partial class MainWindow : Window
    {
        readonly MainViewModel _viewModel;
        bool _closing, _done;

        public MainWindow(MainViewModel viewModel)
        {
            InitializeComponent();
            DataContext = _viewModel = viewModel;
        }

        /// <summary>묻지 않고 닫는다 (마무리는 이미 했다).</summary>
        public void CloseNow()
        {
            _done = true;
            Close();
        }

        // 하던 일을 마무리한 뒤에 닫는다
        protected override async void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (_done) return;
            e.Cancel = true;
            if (_closing) return; // 멈추기를 기다리는 동안 또 눌렀다
            _closing = true;
            try { if (await _viewModel.CloseAsync()) _ = Dispatcher.InvokeAsync(CloseNow); } // 닫는 이벤트 안에서는 다시 닫을 수 없다
            finally { _closing = false; }
        }
    }
}
