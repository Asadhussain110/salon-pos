using System.ComponentModel.DataAnnotations.Schema;
using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Salon.Data;

/// <summary>Local-only counter, one row per device prefix. Never reset by a pull or a restart.</summary>
[Table("bill_counter")]
[PrimaryKey(nameof(Prefix))]
public sealed record BillCounter(string Prefix, long LastNumber, DateTimeOffset UpdatedAt);

public static class BillNumbers
{
    public const int Width = 6;

    public static bool IsValidPrefix(string? prefix) =>
        !string.IsNullOrEmpty(prefix) && prefix.Length <= 6 &&
        prefix.All(character => character is >= 'A' and <= 'Z' or >= '0' and <= '9');

    public static string Format(string prefix, long number)
    {
        if (!IsValidPrefix(prefix))
            throw new ArgumentException("Bill prefix must be 1-6 uppercase letters or digits.", nameof(prefix));
        if (number < 1) throw new ArgumentOutOfRangeException(nameof(number), "Bill numbers start at 1.");
        return prefix + "-" + number.ToString("D" + Width, CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// BIL-11: allocates the next number under BEGIN IMMEDIATE, commits the counter before returning,
/// and never reuses a number. A crash can leave a gap but cannot produce a duplicate.
/// ORDER (ADR-003): call Next BEFORE LocalWriteSession.Begin. These are deliberately two commits;
/// an abandoned/failed/killed checkout burns the returned number rather than risking reuse.
/// Calling Next inside an open write transaction is invalid (SQLite has no nested transactions).
/// </summary>
public static class BillNumberCounter
{
    public static string Next(LocalDatabase database, Action<SalonDbContext, DeviceIdentity>? validate = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(database);

        using var transaction = database.BeginWriteTransaction();
        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        context.Database.UseTransaction(transaction.Transaction);
        var identity = DeviceIdentityStore.GetRequired(context);
        // A second connection may have changed staff eligibility since checkout preflight.
        validate?.Invoke(context, identity);
        long next;
        using (var read = database.Connection.CreateCommand())
        {
            read.Transaction = transaction.Transaction;
            read.CommandText = "select last_number from bill_counter where prefix = $prefix;";
            read.Parameters.AddWithValue("$prefix", identity.BillPrefix);
            var value = read.ExecuteScalar();
            next = value is null or DBNull ? 1 : Convert.ToInt64(value, CultureInfo.InvariantCulture) + 1;
        }
        using (var write = database.Connection.CreateCommand())
        {
            write.Transaction = transaction.Transaction;
            write.CommandText = """
                insert into bill_counter (prefix, last_number, updated_at)
                values ($prefix, $number, $updated)
                on conflict(prefix) do update set last_number = excluded.last_number, updated_at = excluded.updated_at;
                """;
            write.Parameters.AddWithValue("$prefix", identity.BillPrefix);
            write.Parameters.AddWithValue("$number", next);
            write.Parameters.AddWithValue("$updated", (clock ?? TimeProvider.System).GetUtcNow());
            write.ExecuteNonQuery();
        }
        transaction.Commit();
        return BillNumbers.Format(identity.BillPrefix, next);
    }
}
