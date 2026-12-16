using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Windows;
using Salon.Services.Activation;
using Salon.ViewModels;

namespace Salon.App;

public partial class App : Application
{
    private SingleInstanceGuard? _instanceGuard;
    private AppComposition? _composition;
    public WindowsCheckout? Checkout { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            _instanceGuard = SingleInstanceGuard.Acquire("SalonPOS.Salon.App");
        }
        catch (InvalidOperationException)
        {
            Shutdown();
            return;
        }

        try
        {
            var central = Environment.GetEnvironmentVariable("SALON_CENTRAL_URL");
            var dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SalonPOS");
            _composition = new AppComposition(new AppCompositionOptions
            {
                DataDirectory = dataDirectory,
                CentralHttp = new HttpClient
                {
                    BaseAddress = new Uri(string.IsNullOrWhiteSpace(central) ? "http://127.0.0.1:3001/" : central)
                },
                LicensePublicKeys = LicenseKeys(),
                Machine = new WindowsMachineIdentifierSource(),
                AppVersion = typeof(App).Assembly.GetName().Version?.ToString() ?? "0.0.0",
            });
            await _composition.InitializeAsync();
            Checkout = new WindowsCheckout(_composition, dataDirectory);
            _composition.Start();
        }
        catch
        {
            // Startup failure must not leave a half-composed background scheduler.
            if (_composition is not null) await _composition.DisposeAsync();
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_composition is not null) _composition.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _instanceGuard?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Public verification keys are not secrets; deployment supplies kid=base64url pairs.</summary>
    private static IReadOnlyDictionary<string, byte[]> LicenseKeys()
    {
        var keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var configured = Environment.GetEnvironmentVariable("SALON_LICENSE_PUBKEYS");
        foreach (var entry in configured?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [])
        {
            var pair = entry.Split('=', 2);
            if (pair.Length != 2) continue;
            var value = pair[1].Replace('-', '+').Replace('_', '/');
            keys[pair[0]] = Convert.FromBase64String(value + new string('=', (4 - value.Length % 4) % 4));
        }
        return keys;
    }
}