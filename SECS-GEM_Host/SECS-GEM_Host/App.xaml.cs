using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using SECS_GEM_Host.Secs;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host
{
    public partial class App : Application
    {
        readonly ServiceProvider _services = new ServiceCollection()
            .AddSingleton<HsmsHost>()
            .AddSingleton<MainViewModel>()
            .AddSingleton<VidQueryViewModel>()
            .AddSingleton<MainWindow>()
            .BuildServiceProvider();

        protected override void OnStartup(StartupEventArgs e)
        {
#if DEBUG
            SecsSelfCheck.Run();
#endif
            base.OnStartup(e);
            _services.GetRequiredService<MainWindow>().Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _ = _services.GetRequiredService<HsmsHost>().StopAsync(); // sends Separate.req to the equipment
            base.OnExit(e);
        }
    }

}
