using Npgsql;

namespace Salon.Tests;

/// <summary>
/// Direct connection to the local salon harness DB (ADR-001). Superuser postgres
/// bypasses RLS, so tests exercise table constraints and triggers exactly as the
/// server computes them. Every property case runs inside BEGIN..ROLLBACK.
/// If the harness is down these tests FAIL (never skip).
/// </summary>
internal static class TestDb
{
    public const string ConnString = "Host=localhost;Port=5433;Database=salon;Username=postgres;Pooling=false";

    /// <summary>Seed ids from tools/harness/seed_salon.sql.</summary>
    public const string DeviceD1 = "dddddddd-0000-0000-0000-000000000001";

    /// <summary>Runs the body inside a transaction that is always rolled back.</summary>
    private static readonly object DbGate = new();

    /// <summary>Runs the body serially; role/GUC state cannot pollute another pooled connection.</summary>
    public static void InTx(Action<NpgsqlConnection, NpgsqlTransaction> body)
    {
        lock (DbGate)
        {
            using var conn = new NpgsqlConnection(ConnString);
            conn.Open();
            // Attendance tests SET ROLE authenticated, which can otherwise leak via Npgsql's pool.
            using var reset = new NpgsqlCommand("reset role; set request.jwt.claims = '{}';", conn);
            reset.ExecuteNonQuery();
            using var tx = conn.BeginTransaction();
            body(conn, tx);
            tx.Rollback();
        }
    }

    public static async Task<string> MainBranchIdAsync(NpgsqlConnection conn, NpgsqlTransaction tx)
    {
        using var cmd = new NpgsqlCommand("select id from public.branches order by created_at limit 1", conn, tx);
        var raw = await cmd.ExecuteScalarAsync();
        return raw switch
        {
            Guid g => g.ToString(),
            string s => s,
            _ => throw new InvalidOperationException("No branch found in salon DB (seed missing?)"),
        };
    }
}
