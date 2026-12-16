using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Salon.Core;
using Salon.Services.Checkout;
using Salon.ViewModels;

namespace Salon.App;

public sealed class WindowsCheckout
{
    private readonly AppComposition _app;
    private readonly LocalHardware _hardware;

    public WindowsCheckout(AppComposition app, string dataDirectory)
    {
        _app = app;
        _hardware = ReadHardware(Path.Combine(dataDirectory, "checkout-hardware.json"));
        if (!string.IsNullOrWhiteSpace(_hardware.DrawerQueue))
            Drawer = new DrawerService(app.Database, new EscPosDrawer(new WindowsRawPrinter(_hardware.DrawerQueue)),
                () => Allowed(FeatureFlags.CashDrawer), () => true);
        Save = new CheckoutSaveService(app.Database, drawer: Drawer);
        Actions = new ReceiptActions(app.Database, () => Allowed(FeatureFlags.ThermalPrinter),
            canRecord: () => app.Licenses.Current?.IsNewBusinessWriteAllowed == true, elevation: () => app.Elevation);
        Barcode = new CheckoutBarcode(app.Database, () => Allowed(FeatureFlags.Barcode));
    }

    public CheckoutSaveService Save { get; }
    public DrawerService? Drawer { get; }
    public ReceiptActions Actions { get; }
    public CheckoutBarcode Barcode { get; }
    public bool CanPrintThermal => Allowed(FeatureFlags.ThermalPrinter) && !string.IsNullOrWhiteSpace(_hardware.ThermalQueue)
        && _hardware.ThermalWidth is 58 or 80;

    public void Print(Guid bill, Guid actor, bool thermal)
    {
        if (thermal && CanPrintThermal)
            Actions.Print(bill, actor, new ThermalPrinter(new WindowsRawPrinter(_hardware.ThermalQueue!), _hardware.ThermalWidth), true);
        else if (!thermal && !string.IsNullOrWhiteSpace(_hardware.WindowsQueue))
            Actions.Print(bill, actor, new WindowsReceiptPrinter(_hardware.WindowsQueue), false);
        else throw new CheckoutSaveException("The selected receipt printer is unavailable.");
    }

    public void Share(Guid bill, Guid actor, BillShareChannel channel) =>
        Actions.Share(bill, actor, channel, new WindowsBillLinkLauncher());

    private bool Allowed(string flag) => _app.Licenses.Current?.IsNewBusinessWriteAllowed == true &&
        FeatureFlags.IsEnabled(_app.Heartbeat?.Features ?? _app.Activation?.Features, flag);

    private static LocalHardware ReadHardware(string path)
    {
        if (!File.Exists(path)) return new();
        try { return JsonSerializer.Deserialize<LocalHardware>(File.ReadAllText(path)) ?? new(); }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    private sealed record LocalHardware(string? WindowsQueue = null, string? ThermalQueue = null,
        int ThermalWidth = 80, string? DrawerQueue = null);

    private sealed class WindowsBillLinkLauncher : IBillLinkLauncher
    {
        public void Open(string uri)
        {
            using var process = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
    }
}
