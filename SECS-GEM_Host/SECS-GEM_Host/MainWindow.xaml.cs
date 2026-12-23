using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host
{
    public partial class MainWindow : Window
    {
        public MainWindow(MainViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }

        // Ctrl+Z, Ctrl+Y: 글을 치던 칸이 먼저 쓰고, 그 칸에 되돌릴 글이 없으면 흐름 편집의 취소와 복구로 간다.
        // KeyBinding으로는 안 된다: 글 상자는 되돌릴 글이 없어도 이 키를 가져간다
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.KeyboardDevice.Modifiers != ModifierKeys.Control) return;
            var main = (MainViewModel)DataContext;
            var box = e.OriginalSource as TextBoxBase;
            var command = (e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key) switch // 한글 입력 중이면 ImeProcessed로 온다
            {
                Key.Z when box is not { CanUndo: true } => main.UndoCommand,
                Key.Y when box is not { CanRedo: true } => main.RedoCommand,
                _ => null,
            };
            if (command == null) return;
            command.Execute(null);
            e.Handled = true;
        }
    }
}
