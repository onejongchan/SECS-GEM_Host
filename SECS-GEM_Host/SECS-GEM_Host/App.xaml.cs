using System.IO;
using System.Reflection;
using System.Windows;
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
        JobsViewModel? _jobs;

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
                .AddSingleton<LineSession>()
                .AddSingleton<Navigator>()
                .AddSingleton<IDialogs, Dialogs>()
                .AddSingleton<SettingsViewModel>()
                .AddSingleton<MessagesViewModel>()
                .AddSingleton<ScenariosViewModel>()
                .AddSingleton<LinesViewModel>()
                .AddSingleton<JobsViewModel>()
                .AddSingleton<HistoryViewModel>()
                .AddTransient<SendTarget>() // 수동 송신과 SVID 화면이 따로 고른다
                .AddSingleton<ManualSendViewModel>()
                .AddSingleton<VidQueryViewModel>()
                .AddSingleton<MainViewModel>()
                .AddSingleton<MainWindow>()
                .BuildServiceProvider();
            repository.Root.AddAppender(_services.GetRequiredService<UiLogAppender>());
            try
            {
                MainWindow = _services.GetRequiredService<MainWindow>();
                _jobs = _services.GetRequiredService<JobsViewModel>();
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
            _ = _jobs?.DisconnectAsync(); // 실행 중이던 Job의 결과도 저장한다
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

        // 화면 코드의 예상 못 한 오류로 창이 닫혀 편집 중인 내용을 잃지 않게: 로그에 남기고 알린다
        void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Error("Unhandled UI exception", e.Exception);
            MessageBox.Show($"오류가 났습니다: {e.Exception.Message}\n\n자세한 내용은 logs 폴더의 로그에 있습니다.", "SECS/GEM Host", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }
    }
}
