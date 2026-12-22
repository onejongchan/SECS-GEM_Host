using System.IO;
using System.Reflection;
using System.Windows;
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
        readonly ServiceProvider _services = new ServiceCollection()
            .AddSingleton(new HsmsOptions { Mode = HsmsMode.Active }) // IP·Port·Device ID는 Connect 때 화면 값으로 채운다
            .AddSingleton<HsmsConnection>()
            .AddSingleton<UiLogAppender>()
            .AddSingleton<MainViewModel>()
            .AddSingleton<VidQueryViewModel>()
            .AddSingleton<MainWindow>()
            .BuildServiceProvider();

        protected override void OnStartup(StartupEventArgs e)
        {
            var repository = (Hierarchy)LogManager.GetRepository(Assembly.GetEntryAssembly()!);
            XmlConfigurator.Configure(repository, new FileInfo(Path.Combine(AppContext.BaseDirectory, "log4net.config")));
            repository.Root.AddAppender(_services.GetRequiredService<UiLogAppender>());
            base.OnStartup(e);
            _services.GetRequiredService<MainWindow>().Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _ = _services.GetRequiredService<HsmsConnection>().StopAsync(); // sends Separate.req to the equipment
            base.OnExit(e);
        }
    }

}
