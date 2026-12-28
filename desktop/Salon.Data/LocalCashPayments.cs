using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Salon.Data;

/// <summary>
/// Local-only cash markers for salary/commission/bonus paid on this PC. These are not pay records:
/// the authoritative salary_payments row is never replicated and no outbox row is created here.
/// </summary>
public static class LocalCashPayments
{
    public static Guid Record(LocalDatabase database, Guid tillSessionId, decimal amount,
        DateTimeOffset paidAt, Guid actorStaffId, Guid? paymentId = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            throw new ArgumentOutOfRangeException(nameof(amount), "Cash paid must be positive with at most two decimals.");

        var id = paymentId ?? UuidV7.NewGuid();
        using var transaction = database.BeginWriteTransaction();
        using var command = database.Connection.CreateCommand();
        command.Transaction = transaction.Transaction;
        command.CommandText = """
            insert into local_cash_payments (id, amount, paid_at, till_session_id, actor_staff_id)
            values ($id, $amount, $paidAt, $session, $actor) on conflict(id) do nothing;
            """;
        command.Parameters.AddWithValue("$id", id.ToString());
        command.Parameters.AddWithValue("$amount", amount.ToString("0.00", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$paidAt", paidAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$session", tillSessionId.ToString());
        command.Parameters.AddWithValue("$actor", actorStaffId.ToString());
        command.ExecuteNonQuery();
        transaction.Commit();
        return id;
    }

    internal static decimal SumForSession(LocalDatabase database, Guid tillSessionId,
        DateTimeOffset openedAt, DateTimeOffset end)
    {
        using var command = database.Connection.CreateCommand();
        command.CommandText = "select paid_at, amount from local_cash_payments where till_session_id = $session;";
        command.Parameters.AddWithValue("$session", tillSessionId.ToString());
        using var reader = command.ExecuteReader();
        var sum = 0m;
        while (reader.Read())
        {
            var paidAt = DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture);
            if (paidAt >= openedAt && paidAt < end)
                sum += decimal.Parse(reader.GetString(1), CultureInfo.InvariantCulture);
        }
        return sum;
    }
}
