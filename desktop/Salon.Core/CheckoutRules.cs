namespace Salon.Core;

/// <summary>BIL-06/BIL-07 checkout rules that need no database or UI.</summary>
public static class CheckoutRules
{
    public static bool RequiresHelper(string itemType) => itemType == "service";

    /// <summary>A bill without a customer is allowed only without credit and without sharing.</summary>
    public static bool IsWalkInAllowed(bool hasCreditLine, bool isSharing) => !hasCreditLine && !isSharing;
}