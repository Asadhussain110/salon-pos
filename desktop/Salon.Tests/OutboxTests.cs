using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Data;

namespace Salon.Tests;

public sealed class OutboxTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SalonPosOutboxTests", Guid.NewGuid().ToString("N"));

    private string DatabasePath([CallerMemberName] string name = "") => Path.Combine(_directory, name + ".db");
    private string KeyPath([CallerMemberName] string name = "") => Path.Combine(_directory, name + ".key");
    private LocalDatabase Open([CallerMemberName] string name = "") =>
        LocalDatabase.Open(DatabasePath(name), KeyPath(name), new FakeKeyProtector());

    [Fact(DisplayName = "SYN-01: business row and outbox row commit in one transaction")]
    public void SYN01_BusinessRow_And_OutboxRow_CommitTogether()
    {
        using var db = Open();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            context.Database.EnsureCreated();

        var actor = Guid.NewGuid();
        var branch = new Branch(Guid.NewGuid(), "Gulberg", null, null, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        Guid outboxId;
        using (var session = LocalWriteSession.Begin(db, actor))
        {
            var message = session.Add(branch, "branches", "insert", branch.Id);
            outboxId = message.Id;
            Assert.Equal(0, message.Seq);
            session.Commit();
        }

        using var loaded = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Equal(branch.Id, loaded.Branches.Single().Id);
        var outbox = loaded.Outbox.Single();
        Assert.Equal(outboxId, outbox.Id);
        Assert.True(outbox.Seq > 0);
        Assert.Equal("branches", outbox.Table);
        Assert.Equal("insert", outbox.Op);
        Assert.Equal(branch.Id, outbox.RecordId);
        Assert.Equal(actor, outbox.ActorStaffId);
        Assert.Null(outbox.DependsOn);
        Assert.Equal("pending", outbox.Status);
        Assert.Equal(0, outbox.Attempts);
        Assert.Contains("\"name\":\"Gulberg\"", outbox.Payload);
        Assert.DoesNotContain("Gulberg", outbox.ToString());
        Assert.DoesNotContain(outbox.Payload, outbox.ToString());
    }

    [Fact(DisplayName = "SYN-01: a failed outbox insert rolls back the business row")]
    public void SYN01_FailedOutboxInsert_RollsBackBusinessRow()
    {
        using var db = Open();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            context.Database.EnsureCreated();

        var actor = Guid.NewGuid();
        using (var session = LocalWriteSession.Begin(db, actor))
        {
            var branch = new Branch(Guid.NewGuid(), "Gulberg", null, null, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            session.Add(branch, "branches", "insert", branch.Id);
            session.Context.Outbox.Add(new OutboxMessage(
                0, Guid.NewGuid(), "branches", "insert", branch.Id, "{}", actor, null,
                "not-a-status", 0, null, null, null, DateTimeOffset.UtcNow));
            Assert.ThrowsAny<Exception>(() => session.Commit());
        }

        using var loaded = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Empty(loaded.Branches);
        Assert.Empty(loaded.Outbox);
    }

    [Fact(DisplayName = "SYN-01: BEGIN IMMEDIATE blocks a concurrent writer until rollback")]
    public void SYN01_BeginImmediate_BlocksConcurrentWriter()
    {
        using var first = Open();
        using (var context = new SalonDbContext(first.CreateContextOptions<SalonDbContext>()))
            context.Database.EnsureCreated();
        using var second = LocalDatabase.Open(DatabasePath(), KeyPath(), new FakeKeyProtector());
        second.Connection.DefaultTimeout = 1;
        using (var command = second.Connection.CreateCommand())
        {
            command.CommandText = "PRAGMA busy_timeout = 100;";
            command.ExecuteNonQuery();
        }

        using (var session = LocalWriteSession.Begin(first, Guid.NewGuid()))
        {
            var branch = new Branch(Guid.NewGuid(), "Gulberg", null, null, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            session.Add(branch, "branches", "insert", branch.Id);

            using var competing = new SalonDbContext(second.CreateContextOptions<SalonDbContext>());
            competing.Database.SetCommandTimeout(1);
            competing.Branches.Add(new Branch(Guid.NewGuid(), "DHA", null, null, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            var error = Assert.Throws<DbUpdateException>(() => competing.SaveChanges());
            var sqlite = Assert.IsType<SqliteException>(error.InnerException);
            Assert.Contains(sqlite.SqliteErrorCode, new[] { 5, 6 });
        }

        using (var afterRollback = new SalonDbContext(second.CreateContextOptions<SalonDbContext>()))
        {
            afterRollback.Branches.Add(new Branch(Guid.NewGuid(), "DHA", null, null, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            afterRollback.SaveChanges();
            Assert.Equal("DHA", afterRollback.Branches.Single().Name);
        }
    }

    [Fact(DisplayName = "SYN-01: outbox depends_on is persisted for ordered pushes")]
    public void SYN01_OutboxDependsOn_IsPersisted()
    {
        using var db = Open();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            context.Database.EnsureCreated();

        var actor = Guid.NewGuid();
        var branch = new Branch(Guid.NewGuid(), "Gulberg", null, null, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var category = new ServiceCategory(Guid.NewGuid(), "Hair", 0, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        Guid parentId;
        using (var session = LocalWriteSession.Begin(db, actor))
        {
            parentId = session.Add(branch, "branches", "insert", branch.Id).Id;
            session.Add(category, "service_categories", "insert", category.Id, parentId);
            session.Commit();
        }

        using var loaded = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Equal(parentId, loaded.Outbox.Single(message => message.Table == "service_categories").DependsOn);
    }

    [Fact(DisplayName = "SYN-01: outbox rejects forbidden and unknown tables")]
    public void SYN01_Outbox_RejectsForbiddenTables()
    {
        Assert.Equal(29, OutboxTables.Replicated.Count);
        var forbidden = new[]
        {
            "staff_pay", "salary_payments", "commission_rules", "ledger_accounts",
            "journal_entries", "journal_lines", "audit_log", "outbox", "not_a_table",
        };
        Assert.All(forbidden, table =>
            Assert.Throws<ArgumentException>(() => OutboxMessage.Create(table, "insert", Guid.NewGuid(), "{}", Guid.NewGuid())));

        using var db = Open();
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        context.Database.EnsureCreated();
        var modelTables = context.Model.GetEntityTypes()
            .Where(entity => !OutboxTables.LocalOnly.Contains(entity.GetTableName()!))
            .Select(entity => entity.GetTableName()!)
            .OrderBy(table => table, StringComparer.Ordinal);
        Assert.Equal(modelTables, OutboxTables.Replicated.Append(OutboxTables.BillShares).OrderBy(table => table, StringComparer.Ordinal));
    }

    [Fact(DisplayName = "SYN-01: outbox payload uses snake_case columns and string money")]
    public void SYN01_OutboxPayload_UsesSnakeCase_AndStringMoney()
    {
        var payment = new BillPayment(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "cash", 125.50m, null,
            DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow);
        var payload = OutboxPayload.Serialize(payment);
        using var json = JsonDocument.Parse(payload);
        var root = json.RootElement;

        Assert.True(root.TryGetProperty("bill_id", out _));
        Assert.True(root.TryGetProperty("branch_id", out _));
        Assert.Equal(JsonValueKind.String, root.GetProperty("amount").ValueKind);
        Assert.Equal("125.50", root.GetProperty("amount").GetString());
        Assert.Equal(JsonValueKind.String, root.GetProperty("created_at").ValueKind);
    }

    [Fact(DisplayName = "SEC-06/F44: staff_private queue payload is exact but never rendered in logs or ToString")]
    public void SEC06_StaffPrivatePayload_ExactFields_AndSafeRendering()
    {
        const string cnic = "3520212345671";
        const string pinHash = "$2a$12$test-only-not-a-real-pin-hash";
        const string emergencyContact = "03001234567";
        var staffId = Guid.NewGuid();
        var lockedUntil = new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);
        var entity = new StaffPrivate(staffId, cnic, pinHash, 5, lockedUntil,
            "Test address", emergencyContact, lockedUntil);

        var payload = OutboxPayload.Serialize(entity);
        using var json = JsonDocument.Parse(payload);
        var root = json.RootElement;
        Assert.Equal(new[]
        {
            "address", "cnic", "emergency_contact", "pin_failed_count", "pin_hash",
            "pin_locked_until", "staff_id", "updated_at",
        }, root.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.True(root.GetProperty("staff_id").GetGuid() == staffId);
        Assert.True(root.GetProperty("cnic").GetString() == cnic);
        Assert.True(root.GetProperty("pin_hash").GetString() == pinHash);
        Assert.True(root.GetProperty("pin_failed_count").GetInt32() == 5);
        Assert.True(root.GetProperty("pin_locked_until").GetDateTimeOffset() == lockedUntil);
        Assert.True(root.GetProperty("emergency_contact").GetString() == emergencyContact);

        var message = OutboxMessage.Create("staff_private", "insert", staffId, payload, staffId);
        var renderings = new[] { entity.ToString(), $"staff={entity}", message.ToString(), $"outbox={message}" };
        foreach (var rendering in renderings)
        {
            Assert.False(rendering.Contains(cnic, StringComparison.Ordinal));
            Assert.False(rendering.Contains(pinHash, StringComparison.Ordinal));
            Assert.False(rendering.Contains(emergencyContact, StringComparison.Ordinal));
        }
    }

    [Fact(DisplayName = "D1: outbox payload omits server-set synced_at, unit_cost and commission columns")]
    public void D1_OutboxPayload_OmitsServerSetColumns()
    {
        var item = new BillItem(
            Id: Guid.NewGuid(), BillId: Guid.NewGuid(), BranchId: Guid.NewGuid(), DeviceId: Guid.NewGuid(),
            ItemType: "service", ServiceId: Guid.NewGuid(), ProductId: null, PackageId: null,
            Description: "Haircut", Quantity: 1m, UnitPrice: 500m, DiscountType: "none", DiscountValue: 0m,
            DiscountAmount: 0m, LineTotal: 500m, StaffId: Guid.NewGuid(), UnitCost: 100m,
            CommissionRatePct: 10m, CommissionAmount: 50m, CreatedAt: DateTimeOffset.UtcNow,
            CreatedBy: Guid.NewGuid(), SyncedAt: DateTimeOffset.UtcNow);
        var payload = OutboxPayload.Serialize(item);
        using var json = JsonDocument.Parse(payload);
        var root = json.RootElement;

        Assert.False(root.TryGetProperty("synced_at", out _));
        Assert.False(root.TryGetProperty("unit_cost", out _));
        Assert.False(root.TryGetProperty("commission_rate_pct", out _));
        Assert.False(root.TryGetProperty("commission_amount", out _));
        Assert.True(root.TryGetProperty("created_by", out _));
        Assert.True(root.TryGetProperty("branch_id", out _));
    }

    [Fact(DisplayName = "D1/F32: purchase_items payload RETAINS client-supplied unit_cost (NOT NULL, no default)")]
    public void D1_OutboxPayload_PurchaseItem_RetainsUnitCost()
    {
        // F32: /sql/02 purchase_items.unit_cost is client-supplied NOT NULL with no default; only
        // bill_items has unit_cost server-set. The payload must keep it or every offline purchase
        // dead-letters on a NOT NULL violation when slice 3 pushes it.
        var item = new PurchaseItem(
            Id: Guid.NewGuid(), PurchaseId: Guid.NewGuid(), BranchId: Guid.NewGuid(), DeviceId: Guid.NewGuid(),
            ProductId: Guid.NewGuid(), Description: "Shampoo bottle", Category: "stock",
            Quantity: 2m, UnitCost: 250.50m, LineTotal: 501m,
            CreatedAt: DateTimeOffset.UtcNow, CreatedBy: Guid.NewGuid(), SyncedAt: DateTimeOffset.UtcNow);
        var payload = OutboxPayload.Serialize(item);
        using var json = JsonDocument.Parse(payload);
        var root = json.RootElement;

        Assert.True(root.TryGetProperty("unit_cost", out var cost));
        Assert.Equal("250.50", cost.GetString());
        Assert.True(root.TryGetProperty("line_total", out _));
        Assert.True(root.TryGetProperty("quantity", out _));
        Assert.False(root.TryGetProperty("synced_at", out _));   // still server-set on every table
        Assert.True(root.TryGetProperty("purchase_id", out _));
        Assert.True(root.TryGetProperty("created_by", out _));
    }

    [Fact(DisplayName = "SYN-01: update path modifies the local row and records op update")]
    public void SYN01_UpdatePath_ModifiesLocalRow()
    {
        using var db = Open();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            context.Database.EnsureCreated();

        var actor = Guid.NewGuid();
        var branch = new Branch(Guid.NewGuid(), "Gulberg", null, null, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        using (var session = LocalWriteSession.Begin(db, actor))
        {
            session.Add(branch, "branches", "insert", branch.Id);
            session.Commit();
        }

        var updated = branch with { Name = "Gulberg II", UpdatedAt = DateTimeOffset.UtcNow };
        using (var session = LocalWriteSession.Begin(db, actor))
        {
            session.Add(updated, "branches", "update", updated.Id);
            session.Commit();
        }

        using var loaded = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Equal("Gulberg II", loaded.Branches.Single().Name);
        Assert.Equal(new[] { "insert", "update" }, loaded.Outbox.OrderBy(message => message.Seq).Select(message => message.Op));
    }

    [Fact(DisplayName = "SYN-03: startup resets inflight outbox rows to pending")]
    public void SYN03_Startup_ResetsInflightToPending()
    {
        var databasePath = DatabasePath();
        var keyPath = KeyPath();
        var actor = Guid.NewGuid();
        var retryAt = new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
        using (var db = LocalDatabase.Open(databasePath, keyPath, new FakeKeyProtector()))
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Database.EnsureCreated();
            context.Outbox.AddRange(
                OutboxMessage.Create("branches", "insert", Guid.NewGuid(), "{}", actor) with
                {
                    Status = "inflight",
                    Attempts = 4,
                    NextAttemptAt = retryAt,
                    ErrorClass = "network",
                    ErrorMessage = "connection reset",
                },
                OutboxMessage.Create("branches", "insert", Guid.NewGuid(), "{}", actor),
                OutboxMessage.Create("branches", "insert", Guid.NewGuid(), "{}", actor) with { Status = "done" },
                OutboxMessage.Create("branches", "insert", Guid.NewGuid(), "{}", actor) with { Status = "dead" });
            context.SaveChanges();
        }

        using (var reopened = LocalDatabase.Open(databasePath, keyPath, new FakeKeyProtector()))
        using (var context = new SalonDbContext(reopened.CreateContextOptions<SalonDbContext>()))
        {
            var rows = context.Outbox.OrderBy(message => message.Seq).ToList();
            Assert.Equal("pending", rows[0].Status);
            Assert.Equal(4, rows[0].Attempts);
            Assert.Equal(retryAt, rows[0].NextAttemptAt);
            Assert.Null(rows[0].ErrorClass);
            Assert.Null(rows[0].ErrorMessage);
            Assert.Equal("pending", rows[1].Status);
            Assert.Equal("done", rows[2].Status);
            Assert.Equal("dead", rows[3].Status);
        }
    }

    [Fact(DisplayName = "SYN-02: outbox ids are unique UUIDv7 values with the RFC variant")]
    public void SYN02_OutboxIds_AreUuidV7()
    {
        var ids = Enumerable.Range(0, 1000).Select(_ => UuidV7.NewGuid()).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var id in ids)
        {
            var text = id.ToString("D");
            Assert.Equal('7', text[14]);
            Assert.Contains(text[19], "89ab");
            var compact = text.Replace("-", "");
            var timestamp = Convert.ToInt64(compact[..12], 16);
            Assert.True(Math.Abs(now - timestamp) < 60_000, $"UUIDv7 timestamp drift for {id}");
        }
    }

    [Fact(DisplayName = "D4: local outbox schema matches the prescribed columns")]
    public void D4_OutboxSchema_MatchesDesign()
    {
        using var db = Open();
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        context.Database.EnsureCreated();

        var columns = new List<string>();
        var primaryKeys = new HashSet<string>(StringComparer.Ordinal);
        using (var command = db.Connection.CreateCommand())
        {
            command.CommandText = "PRAGMA table_info(outbox);";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                columns.Add(reader.GetString(1));
                if (reader.GetInt64(5) > 0) primaryKeys.Add(reader.GetString(1));
            }
        }

        Assert.Equal(
            new[]
            {
                "seq", "id", "table", "op", "record_id", "payload", "actor_staff_id", "depends_on",
                "status", "attempts", "next_attempt_at", "error_class", "error_message", "created_at",
            },
            columns);
        Assert.Equal(new[] { "seq" }, primaryKeys);

        var entity = context.Model.FindEntityType(typeof(OutboxMessage))!;
        var idIndex = entity.GetIndexes().Single(index => index.Properties.Any(property => property.Name == nameof(OutboxMessage.Id)));
        Assert.True(idIndex.IsUnique);

        using var schemaCommand = db.Connection.CreateCommand();
        schemaCommand.CommandText = "select sql from sqlite_schema where type = 'table' and name = 'outbox';";
        var createSql = Assert.IsType<string>(schemaCommand.ExecuteScalar());
        Assert.Contains("status in", createSql, StringComparison.Ordinal);
        Assert.Contains("op in", createSql, StringComparison.Ordinal);

        var uniqueIndexes = new List<string>();
        using (var indexCommand = db.Connection.CreateCommand())
        {
            indexCommand.CommandText = "PRAGMA index_list(outbox);";
            using var reader = indexCommand.ExecuteReader();
            while (reader.Read())
                if (reader.GetInt64(2) == 1) uniqueIndexes.Add(reader.GetString(1));
        }
        Assert.Contains(uniqueIndexes, index => index.Contains("id", StringComparison.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    private sealed class FakeKeyProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(value => (byte)(value ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(value => (byte)(value ^ 0xa5)).ToArray();
    }
}
