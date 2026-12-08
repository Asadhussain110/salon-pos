namespace Salon.Core;

/// <summary>
/// LIC-08: pure plan + per-salon feature gate. Unknown or missing flags are off.
/// Per-PC hardware choices (printer, drawer port, scanner) are local settings, not flags.
/// </summary>
public static class FeatureFlags
{
    public const string Fingerprint = "fingerprint";
    public const string Barcode = "barcode";
    public const string CashDrawer = "cash_drawer";
    public const string ThermalPrinter = "thermal_printer";
    public const string Inventory = "inventory";
    public const string MultiBranch = "multi_branch";

    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        Fingerprint, Barcode, CashDrawer, ThermalPrinter, Inventory, MultiBranch
    };

    public static bool IsEnabled(IReadOnlyDictionary<string, bool>? features, string? flag) =>
        flag is not null && Known.Contains(flag) && features is not null &&
        features.TryGetValue(flag, out var enabled) && enabled;
}