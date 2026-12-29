using System.Net;
using System.Text.RegularExpressions;
using Salon.Data;
using Salon.Sync;
namespace Salon.Tests;

/// <summary>D4/SYN-05 dead-letter list, retry and audited resolve (platform-neutral model, no UI).</summary>
public sealed class DeadLetterTests : IDisposable
{
    private readonly SyncTestHost _host = new();
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SYN05_B10_ListRequiresActiveManager()
    {
        using var db = _host.OpenInitialized();
        var (owner, manager, helper, inactive) = SeedStaff(db);
        SeedDead(db, owner, "purchases", "validation", "bad", 1);
        foreach (var denied in new[] { helper, inactive, Guid.NewGuid() })
            Assert.Throws<DeadLetterPermissionException>(() => DeadLetters.List(db, denied));
        Assert.Single(DeadLetters.List(db, manager));
    }

    [Fact(DisplayName = "SYN-05: dead-letter list shows table/op/class/message/attempts/created/actor, filters, and includes money rows")]
    public void SYN05_DeadLetter_List_ShowsFields_Filters_AndIncludesMoneyRows()
    {
        using var db = _host.OpenInitialized();
        var (owner, _, _, _) = SeedStaff(db);
        var created = new DateTimeOffset(2026, 11, 22, 9, 0, 0, TimeSpan.Zero);
        var bills = SeedDead(db, owner, "bills", "validation", "credit is not allowed for this customer", 1, createdAt: created);
        var payment = SeedDead(db, owner, "bill_payments", "dependency", "insert violates foreign key", 3, createdAt: created);
        var customer = SeedDead(db, owner, "customers", "validation", "duplicate key value violates unique constraint", 1, createdAt: created);
        SeedDead(db, owner, "branches", "validation", "not dead yet", 1, status: "pending");

        var all = DeadLetters.List(db, owner);
        Assert.Equal(new[] { bills.Seq, payment.Seq, customer.Seq }, all.Select(row => row.Seq));
        Assert.Equal("bills", all[0].Table); Assert.Equal("insert", all[0].Op); Assert.Equal("validation", all[0].ErrorClass);
        Assert.Equal(1, all[0].Attempts); Assert.Equal(created, all[0].CreatedAt);
        Assert.Equal(owner, all[0].ActorStaffId); Assert.Equal("Owner Ayesha", all[0].ActorName);
        Assert.Equal("credit is not allowed for this customer", all[0].ServerMessage);
        Assert.Contains(all, row => row.Table == "bills"); Assert.Contains(all, row => row.Table == "bill_payments");
        Assert.Equal(new[] { bills.Seq }, DeadLetters.List(db, owner, table: "bills").Select(row => row.Seq));
        Assert.Equal(new[] { payment.Seq }, DeadLetters.List(db, owner, errorClass: "dependency").Select(row => row.Seq));
    }

    [Fact(DisplayName = "SYN-05/SEC-06: listed server messages never contain tokens, PIN hashes, CNIC or phone numbers")]
    public void SYN05_DeadLetter_ListedMessages_RedactSensitiveValues()
    {
        using var db = _host.OpenInitialized();
        var (owner, _, _, _) = SeedStaff(db);
        var sensitive = "invalid phone 03211234567 cnic 3520212345671 pin $2a$12$abcdefghijklmnopqrstuv bearer eyJhbGciOi.eyJzdWIi.SflKxwRJ";
        SeedDead(db, Guid.NewGuid(), "customers", "validation", sensitive, 1);
        var message = DeadLetters.List(db, owner).Single().ServerMessage;
        Assert.DoesNotContain("03211234567", message); Assert.DoesNotContain("3520212345671", message);
        Assert.DoesNotContain("$2a$12$", message); Assert.DoesNotContain("eyJhbGciOi", message);
    }

    [Fact(DisplayName = "SYN-05: retry resets a dead row for the worker, only for manager/owner, while dependants keep waiting")]
    public async Task SYN05_Retry_ResetsRow_ManagerOnly_DependantsWait()
    {
        using var db = _host.OpenInitialized();
        var (owner, _, helper, _) = SeedStaff(db);
        var actor = Guid.NewGuid();
        var bill = SeedDead(db, actor, "bills", "validation", "credit is not allowed", 3);
        Guid child;
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            var row = OutboxMessage.Create("bill_items", "insert", Guid.NewGuid(), "{}", actor, bill.Id);
            context.Outbox.Add(row); context.SaveChanges(); child = row.Id;
        }
        Assert.Throws<DeadLetterPermissionException>(() => DeadLetters.Retry(db, bill.Seq, helper));
        DeadLetters.Retry(db, bill.Seq, owner);
        using (var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            var retried = verify.Outbox.Single(row => row.Seq == bill.Seq);
            Assert.Equal("pending", retried.Status); Assert.Equal(0, retried.Attempts);
            Assert.Null(retried.ErrorClass); Assert.Null(retried.ErrorMessage); Assert.Null(retried.NextAttemptAt);
            Assert.Equal("pending", verify.Outbox.Single(row => row.Id == child).Status);
        }
        var rest = new RecordingRestClient();
        rest.Failure = batch => batch.Table == "bills" ? new SalonRestException("bills", HttpStatusCode.BadRequest, "P0001", "still invalid") : null;
        await new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest, new FixedTimeProvider(Now)).PushPendingAsync();
        Assert.Contains(rest.Batches, batch => batch.Table == "bills");
        Assert.DoesNotContain(rest.Batches, batch => batch.Table == "bill_items");
        using (var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            Assert.Equal("dead", verify.Outbox.Single(row => row.Seq == bill.Seq).Status);
            Assert.Equal("pending", verify.Outbox.Single(row => row.Id == child).Status);
        }
    }

    [Fact(DisplayName = "SYN-05: resolve requires a note, is attributed to the named actor, is audited, and never deletes the row")]
    public void SYN05_Resolve_RequiresNote_AttributesActor_KeepsRowDead()
    {
        using var db = _host.OpenInitialized();
        var (owner, manager, helper, inactive) = SeedStaff(db);
        var dead = SeedDead(db, owner, "bills", "validation", "credit is not allowed", 2);
        var at = new DateTimeOffset(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);
        Assert.Throws<ArgumentException>(() => DeadLetters.Resolve(db, dead.Seq, owner, "   "));
        Assert.Throws<DeadLetterPermissionException>(() => DeadLetters.Resolve(db, dead.Seq, helper, "fixed"));
        Assert.Throws<DeadLetterPermissionException>(() => DeadLetters.Resolve(db, dead.Seq, inactive, "fixed"));
        Assert.Throws<DeadLetterPermissionException>(() => DeadLetters.Retry(db, dead.Seq, inactive));
        DeadLetters.Resolve(db, dead.Seq, manager, "Customer paid the old dues; bill re-entered manually.", at);
        var entry = DeadLetters.List(db, manager).Single();
        Assert.True(entry.Resolved); Assert.Equal("Customer paid the old dues; bill re-entered manually.", entry.ResolvedNote);
        Assert.Equal("Manager Bilal", entry.ResolvedByActorName); Assert.Equal(at, entry.ResolvedAt!.Value);
        using (var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            Assert.Equal("dead", verify.Outbox.Single(row => row.Seq == dead.Seq).Status);
        Assert.Throws<InvalidOperationException>(() => DeadLetters.Resolve(db, dead.Seq, owner, "again", at));
        Assert.Throws<InvalidOperationException>(() => DeadLetters.Retry(db, dead.Seq, owner));
        Assert.Throws<DeadLetterPermissionException>(() => DeadLetters.Retry(db, dead.Seq, Guid.NewGuid()));
        var pending = SeedDead(db, owner, "branches", "validation", "x", 1, status: "pending");
        Assert.Throws<InvalidOperationException>(() => DeadLetters.Resolve(db, pending.Seq, owner, "note", at));
    }

    [Fact(DisplayName = "SYN-05: no production code path can delete an outbox or money row")]
    public void SYN05_NoProductionCodePath_CanDeleteOutboxOrMoneyRows()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "sql", "02_salon_template.sql")))
            directory = directory.Parent!;
        Assert.NotNull(directory);
        // Every production project that can reference Salon.Data is scanned, not just Salon.Data/Salon.Sync.
        var sources = Directory.GetDirectories(Path.Combine(directory.FullName, "desktop"))
            .Where(project => Directory.EnumerateFiles(project, "*.csproj").Any() && Path.GetFileName(project) != "Salon.Tests")
            .SelectMany(project => Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .ToList();
        Assert.Contains(sources, path => path.EndsWith("LocalSchema.cs", StringComparison.Ordinal));
        Assert.Contains(sources, path => path.EndsWith("OutboxPushWorker.cs", StringComparison.Ordinal));
        Assert.Contains(sources, path => path.EndsWith("DeadLetter.cs", StringComparison.Ordinal));

        // Raw delete SQL is banned outright (concatenated table names included); bulk EF deletes and
        // set-level Remove are banned; DROP TABLE is allowed only in the versioned legacy rebuild.
        var rawDelete = new Regex(@"(?i)\bdelete\s+from\b");
        var dropTable = new Regex(@"(?i)\bdrop\s+table\b");
        var bulkDelete = new Regex(@"(?i)\.(ExecuteDelete\w*|ExecuteSql\w*)\s*\(");
        var setDelete = new Regex(@"(?i)\.(Outbox|Bills|BillItems|BillPayments|ReceivablePayments|ReceivableWriteoffs|PayablePayments|Purchases|PurchaseItems|StockMovements|Expenses|StaffAdvances|TillSessions|TillEntries)\s*\.\s*(Remove|RemoveRange)\s*\(");
        // Pin the patterns against the known bypass shapes so a regex regression fails loudly.
        Assert.Matches(rawDelete, "delete from \"table\" || name;");
        Assert.Matches(dropTable, "drop table outbox;");
        Assert.Matches(bulkDelete, "await context.Outbox.ExecuteDeleteAsync();");
        Assert.Matches(bulkDelete, "context.Database.ExecuteSqlRaw(\"delete from outbox\");");
        Assert.Matches(setDelete, "context.Bills.Remove(bill);");
        foreach (var path in sources)
        {
            var source = File.ReadAllText(path);
            Assert.False(rawDelete.IsMatch(source), $"{path} contains delete-from SQL; outbox and money rows are never deleted.");
            Assert.False(bulkDelete.IsMatch(source), $"{path} issues a bulk EF delete.");
            Assert.False(setDelete.IsMatch(source), $"{path} stages EF deletes of outbox or money rows.");
            var lineNumber = 0;
            foreach (var line in File.ReadLines(path))
            {
                lineNumber++;
                Assert.False(dropTable.IsMatch(line) && !line.Contains("legacy_v3_", StringComparison.Ordinal) && !line.Contains("legacy_v9_", StringComparison.Ordinal),
                    $"{path}:{lineNumber} drops a table outside the versioned legacy rebuild.");
            }
        }
    }

    [Fact(DisplayName = "SYN-05: SaveChanges itself refuses staged deletes of outbox and money rows")]
    public void SYN05_SaveChanges_RefusesToDeleteOutboxAndMoneyRows()
    {
        using var db = _host.OpenInitialized();
        var (owner, _, _, _) = SeedStaff(db);
        var dead = SeedDead(db, owner, "bills", "validation", "credit is not allowed", 1);
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        context.Outbox.Remove(context.Outbox.Single(row => row.Seq == dead.Seq));
        Assert.Throws<InvalidOperationException>(() => context.SaveChanges());
        context.ChangeTracker.Clear();
        context.Remove(context.Outbox.Single(row => row.Seq == dead.Seq)); // context-level path a static regex cannot see
        Assert.Throws<InvalidOperationException>(() => context.SaveChanges());
        context.ChangeTracker.Clear();
        context.RemoveRange(context.Outbox.ToList());
        Assert.Throws<InvalidOperationException>(() => context.SaveChanges());
        context.ChangeTracker.Clear();
        // A money entity is protected the same way, and the failed attempts deleted nothing.
        var branch = Guid.NewGuid(); var device = Guid.NewGuid(); var bill = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        context.Branches.Add(new Branch(branch, "B", null, null, true, now, now));
        context.Devices.Add(new Device(device, branch, "PC", "D1", "windows", true, false, now, now));
        context.Bills.Add(new Bill(bill, "D1-000001", branch, device, null, null, null, 0m, "none", 0m, 0m, 0m, 0m, "completed", null, null, null, null, now, owner, now));
        context.SaveChanges();
        context.Bills.Remove(context.Bills.Single(row => row.Id == bill));
        Assert.Throws<InvalidOperationException>(() => context.SaveChanges());
        context.ChangeTracker.Clear();
        Assert.Equal(1, context.Outbox.Count(row => row.Seq == dead.Seq));
        Assert.Equal(1, context.Bills.Count(row => row.Id == bill));
    }

    internal static (Guid Owner, Guid Manager, Guid Helper, Guid InactiveManager) SeedStaff(LocalDatabase db)
    {
        var owner = Guid.NewGuid(); var manager = Guid.NewGuid(); var helper = Guid.NewGuid(); var inactive = Guid.NewGuid();
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        foreach (var (id, name, role, active) in new[]
                 {
                     (owner, "Owner Ayesha", "owner", true), (manager, "Manager Bilal", "manager", true),
                     (helper, "Helper Sana", "helper", true), (inactive, "Ex-Manager Rida", "manager", false),
                 })
            context.Staff.Add(new Staff(id, null, name, role, null, null, new DateOnly(2026, 1, 1), null, active, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        context.SaveChanges();
        return (owner, manager, helper, inactive);
    }

    private static OutboxMessage SeedDead(LocalDatabase db, Guid actor, string table, string errorClass, string message,
        int attempts, string status = "dead", DateTimeOffset? createdAt = null)
    {
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        var row = OutboxMessage.Create(table, "insert", Guid.NewGuid(), "{}", actor, createdAt: createdAt);
        context.Outbox.Add(row); context.SaveChanges();
        using var command = db.Connection.CreateCommand();
        command.CommandText = "update outbox set status=$status, attempts=$attempts, error_class=$class, error_message=$message where seq=$seq;";
        command.Parameters.AddWithValue("$status", status);
        command.Parameters.AddWithValue("$attempts", attempts);
        command.Parameters.AddWithValue("$class", errorClass);
        command.Parameters.AddWithValue("$message", message);
        command.Parameters.AddWithValue("$seq", row.Seq);
        command.ExecuteNonQuery();
        return row;
    }

    public void Dispose() => _host.Dispose();
}
