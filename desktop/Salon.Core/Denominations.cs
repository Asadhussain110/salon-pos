namespace Salon.Core;

/// <summary>
/// FIN-06 denominations for PKR: 5000, 1000, 500, 100, 50, 20, 10 notes and
/// 5, 2, 1 coins. Used for till opening, closing and top-ups (D7); the total
/// must equal the amount entered.
/// </summary>
public static class Denominations
{
    /// <summary>PKR denominations, largest first (FIN-06).</summary>
    public static readonly decimal[] Denoms = { 5000m, 1000m, 500m, 100m, 50m, 20m, 10m, 5m, 2m, 1m };

    /// <summary>Counts aligned with <see cref="Denoms"/> (same order).</summary>
    public static decimal Total(IReadOnlyList<int> counts)
    {
        ValidateCounts(counts);
        decimal sum = 0m;
        for (var i = 0; i < Denoms.Length; i++)
            sum += Denoms[i] * counts[i];
        return sum;
    }

    /// <summary>
    /// Builds a counts array from (denomination, count) pairs; unknown denominations
    /// and duplicate pairs are rejected. Counts cannot be negative.
    /// Note: Matches/Total also throw (rather than return false) when counts are
    /// malformed (wrong length or negative) - that is documented behaviour.
    /// </summary>
    public static int[] FromCounts(IReadOnlyList<(decimal Denom, int Count)> pairs)
    {
        var counts = new int[Denoms.Length];
        var seen = new HashSet<decimal>();
        foreach (var (denom, count) in pairs)
        {
            var index = Array.FindIndex(Denoms, d => d == denom);
            if (index < 0)
                throw new BillValidationException($"Unknown PKR denomination: {denom}");
            if (!seen.Add(denom))
                throw new BillValidationException($"Duplicate denomination pair: {denom}");
            if (count < 0)
                throw new BillValidationException("Denomination counts cannot be negative");
            counts[index] = count;
        }
        return counts;
    }

    /// <summary>FIN-06: the denomination total must equal the amount exactly.</summary>
    public static bool Matches(decimal amount, IReadOnlyList<int> counts) =>
        Total(counts) == amount;

    /// <summary>FIN-06 validation that throws instead of returning false.</summary>
    public static void RequireMatch(decimal amount, IReadOnlyList<int> counts)
    {
        if (!Matches(amount, counts))
            throw new BillValidationException(
                $"Denomination total {Total(counts)} does not equal the amount {amount}");
    }

    private static void ValidateCounts(IReadOnlyList<int> counts)
    {
        if (counts is null || counts.Count != Denoms.Length)
            throw new BillValidationException(
                $"Denomination counts must have exactly {Denoms.Length} entries");
        if (counts.Any(c => c < 0))
            throw new BillValidationException("Denomination counts cannot be negative");
    }
}
