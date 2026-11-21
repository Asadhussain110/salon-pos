using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Salon.Data;

/// <summary>Versioned local SQLite schema. EnsureCreated bootstraps version 1 only; every later change is an ordered step.</summary>
public static class LocalSchema
{
    public const int CurrentVersion = 2;
    private static readonly IReadOnlyList<Action<SqliteConnection, SqliteTransaction>> UpgradeSteps =
    [
        AddLocalCashPayments,
    ];

    public static void Upgrade(SqliteConnection connection)
    {
        InitializeVersionOne(connection);
        var version = ReadVersion(connection);
        if (version > CurrentVersion)
            throw new InvalidOperationException($"Local database schema version {version} is newer than supported version {CurrentVersion}.");

        while (version < CurrentVersion)
        {
            using var transaction = connection.BeginTransaction(deferred: false);
            UpgradeSteps[version - 1](connection, transaction);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "update schema_version set version = $version where id = 1;";
            command.Parameters.AddWithValue("$version", version + 1);
            command.ExecuteNonQuery();
            transaction.Commit();
            version++;
        }
    }

    private static void InitializeVersionOne(SqliteConnection connection)
    {
        if (TableExists(connection, "schema_version")) return;
        var fresh = Scalar<long>(connection,
            "select count(*) from sqlite_schema where name not like 'sqlite_%';") == 0;
        if (fresh)
        {
            using var context = new SalonDbContext(
                new DbContextOptionsBuilder<SalonDbContext>().UseSqlite(connection).Options);
            context.Database.EnsureCreated();
        }

        using var transaction = connection.BeginTransaction(deferred: false);
        Execute(connection, transaction, """
            create table schema_version (
              id integer primary key check (id = 1),
              version integer not null check (version >= 1));
            insert into schema_version (id, version) values (1, 1);
            """);
        transaction.Commit();
    }

    private static void AddLocalCashPayments(SqliteConnection connection, SqliteTransaction transaction) =>
        Execute(connection, transaction, """
            create table if not exists local_cash_payments (
              id text not null primary key,
              amount text not null,
              paid_at text not null,
              till_session_id text not null,
              actor_staff_id text not null);
            create index if not exists ix_local_cash_payments_session
              on local_cash_payments (till_session_id);
            """);

    private static int ReadVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "select version from schema_version where id = 1;";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from sqlite_schema where type = 'table' and name = $name;";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static T Scalar<T>(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (T?)Convert.ChangeType(command.ExecuteScalar(), typeof(T))
            ?? throw new InvalidOperationException("Local schema query returned no value.");
    }
}
