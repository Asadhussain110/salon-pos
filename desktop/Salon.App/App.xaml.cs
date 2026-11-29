using System.Windows;
using Salon.Services.Activation;

namespace Salon.App;

public partial class App : Application
{
    private SingleInstanceGuard? _instanceGuard;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            _instanceGuard = SingleInstanceGuard.Acquire("SalonPOS.Salon.App");
        }
        catch (InvalidOperationException)
        {
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instanceGuard?.Dispose();
        base.OnExit(e);
    }
}
