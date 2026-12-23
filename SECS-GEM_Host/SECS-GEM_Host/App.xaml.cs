using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using log4net;
using log4net.Config;
using log4net.Repository.Hierarchy;
using Microsoft.Extensions.DependencyInjection;
using SecsGem;
using SECS_GEM_Host.Services;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host
{
    public partial class App : Application
    {
        static readonly ILog Log = LogManager.GetLogger(typeof(App));
        ServiceProvider? _services;

        protected override void OnStartup(StartupEventArgs e)
        {
            var repository = (Hierarchy)LogManager.GetRepository(Assembly.GetEntryAssembly()!);
            XmlConfigurator.Configure(repository, new FileInfo(Path.Combine(AppContext.BaseDirectory, "log4net.config")));
            DispatcherUnhandledException += OnUnhandled;
            base.OnStartup(e);

            var data = DataFolder(e.Args);
            _services = new ServiceCollection()
                .AddSingleton(new HsmsOptions { Mode = HsmsMode.Active }) // IP·Port·Device ID는 연결할 때 환경 설정 값으로 채운다
                .AddSingleton<HsmsConnection>()
                .AddSingleton<UiLogAppender>()
                .AddSingleton(_ => new ProjectStore(data))
                .AddSingleton<SecsSession>()
                .AddSingleton<Navigator>()
                .AddSingleton<IDialogs, Dialogs>()
                .AddSingleton<SettingsViewModel>()
                .AddSingleton<MessagesViewModel>()
                .AddSingleton<ScenariosViewModel>()
                .AddSingleton<HistoryViewModel>()
                .AddSingleton<ManualSendViewModel>()
                .AddSingleton<VidQueryViewModel>()
                .AddSingleton<MainViewModel>()
                .AddSingleton<MainWindow>()
                .BuildServiceProvider();
            repository.Root.AddAppender(_services.GetRequiredService<UiLogAppender>());
            try
            {
                MainWindow = _services.GetRequiredService<MainWindow>();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show($"프로젝트 폴더를 열지 못했습니다: {data}\n\n{ex.Message}", "SECS/GEM Host", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
                return;
            }
            MainWindow.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _ = _services?.GetRequiredService<HsmsConnection>().StopAsync(); // sends Separate.req to the equipment
            base.OnExit(e);
        }

        // 프로젝트 폴더: --data <폴더>, 없으면 문서\SECS-GEM_Host
        static string DataFolder(string[] args)
        {
            int i = Array.FindIndex(args, a => a.Equals("--data", StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length
                ? args[i + 1]
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SECS-GEM_Host");
        }

        // DataGrid는 스크롤할 것이 없어도 마우스 휠을 먹는다: 표를 담은 창으로 넘긴다 (App.xaml의 InlineGrid)
        void ScrollParent(object sender, MouseWheelEventArgs e)
        {
            if (sender is not FrameworkElement { Parent: UIElement panel }) return;
            e.Handled = true;
            panel.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent });
        }

        // 화면 코드의 예상 못 한 오류로 창이 닫혀 편집 중인 내용을 잃지 않게: 로그에 남기고 알린다
        void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Error("Unhandled UI exception", e.Exception);
            MessageBox.Show($"오류가 났습니다: {e.Exception.Message}\n\n자세한 내용은 logs 폴더의 로그에 있습니다.", "SECS/GEM Host", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }
    }
}
