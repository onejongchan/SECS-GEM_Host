using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using log4net;
using log4net.Config;
using log4net.Repository.Hierarchy;
using Microsoft.Extensions.DependencyInjection;
using SecsGem;
using SecsGem.Simulation;
using SECS_GEM_Host.Services;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host
{
    public partial class App : Application
    {
        static readonly ILog Log = LogManager.GetLogger(typeof(App));
        ProjectFolders? _folders;
        ServiceProvider? _services; // 연 프로젝트의 것

        static Hierarchy Repository => (Hierarchy)LogManager.GetRepository(Assembly.GetEntryAssembly()!);

        protected override void OnStartup(StartupEventArgs e)
        {
            XmlConfigurator.Configure(Repository, new FileInfo(Path.Combine(AppContext.BaseDirectory, "log4net.config")));
            DispatcherUnhandledException += OnUnhandled;
            base.OnStartup(e);
            _folders = ProjectFolders.From(e.Args);
            if (!Open(_folders.Last)) Shutdown(1);
        }

        // 프로젝트 하나의 서비스와 창을 만들어 보인다. 폴더를 열 수 없으면 알리고 false
        bool Open(string project)
        {
            var folder = _folders!.PathOf(project);
            var services = new ServiceCollection()
                .AddSingleton(new HsmsOptions { Mode = HsmsMode.Active }) // 나머지는 연결할 때 환경 설정 값으로 채운다
                .AddSingleton<HsmsConnection>()
                .AddSingleton<UiLogAppender>()
                .AddSingleton(_folders)
                .AddSingleton(_ => new ProjectStore(folder, project))
                .AddSingleton<SecsSession>()
                .AddSingleton<LineSession>()
                .AddSingleton<Navigator>()
                .AddSingleton<IDialogs, Dialogs>()
                .AddSingleton<SettingsViewModel>()
                .AddSingleton<MessagesViewModel>()
                .AddSingleton<ScenariosViewModel>()
                .AddSingleton<SuitesViewModel>()
                .AddSingleton<LinesViewModel>()
                .AddSingleton<JobsViewModel>()
                .AddSingleton<HistoryViewModel>()
                .AddTransient<SendTarget>() // 수동 송신, 목록 화면과 값 확인 창이 따로 고른다
                .AddTransient<CommLogViewModel>() // 수동 송신과 통신 로그 창이 따로 찾고 고른다
                .AddSingleton<ManualSendViewModel>()
                .AddSingleton<ValuesViewModel>()
                .AddSingleton<IdListViewModel>()
                .AddSingleton<MainViewModel>()
                .AddSingleton<MainWindow>()
                .BuildServiceProvider();
            UiLogAppender? log = null;
            var before = MainWindow; // 바꾸는 창. 처음이면 null (새로 만드는 창이 곧 MainWindow가 된다)
            MainWindow window;
            try
            {
                Repository.Root.AddAppender(log = services.GetRequiredService<UiLogAppender>());
                window = services.GetRequiredService<MainWindow>();
                _folders.Last = project;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Repository.Root.RemoveAppender(log);
                MessageBox.Show($"프로젝트 폴더를 열지 못했습니다: {folder}\n\n{ex.Message}", "SECS/GEM Host", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            services.GetRequiredService<Navigator>().OpenProjectAsync = SwitchAsync;
            if (before != null) // 같은 자리에
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                (window.Left, window.Top, window.Width, window.Height) = (before.RestoreBounds.Left, before.RestoreBounds.Top, before.RestoreBounds.Width, before.RestoreBounds.Height);
                window.WindowState = before.WindowState;
            }
            (_services, MainWindow) = (services, window);
            window.Show();
            return true;
        }

        // 지금 창에서 하던 일을 마무리하고 다른 프로젝트의 창으로 바꾼다
        async Task SwitchAsync(string project)
        {
            var (services, window) = (_services!, (MainWindow)MainWindow);
            if (!await services.GetRequiredService<MainViewModel>().CloseAsync() || !Open(project)) return;
            window.CloseNow();
            Repository.Root.RemoveAppender(services.GetRequiredService<UiLogAppender>());
            await services.DisposeAsync();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            // 창을 닫을 때 이미 했다. Windows가 끝나면서 묻지 않고 닫을 때를 위해 남긴다
            _ = _services?.GetRequiredService<HsmsConnection>().StopAsync(); // sends Separate.req to the equipment
            _ = _services?.GetRequiredService<JobsViewModel>().DisconnectAsync(); // 실행 중이던 Job의 결과도 저장한다
            base.OnExit(e);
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
