namespace Salon.Core;

/// <summary>BIL-06 checkout helper rule that needs no database or UI.</summary>
public static class CheckoutRules
{
    public static bool RequiresHelper(string itemType) => itemType == "service";
}
