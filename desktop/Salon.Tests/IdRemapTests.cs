using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Salon.Data;
using Salon.Services.Checkout;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed class IdRemapTests : IDisposable
{
    private readonly SyncTestHost _host = new();
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    [Theory(DisplayName = "SYN-09/SYN-02: phone, barcode and category-name 23505 fetch and remap atomically")]
    [InlineData("customers", "phone", "03211234567")]
    [InlineData("products", "barcode", "BC-12345")]
    [InlineData("service_categories", "name", "Hair")]
    public async Task SYN09_SYN02_BusinessConflicts_FetchAndRemap(string table, string key, string value)
    {
        using var db = _host.OpenInitialized(table);
        var oldId = UuidV7.NewGuid(); var newId = UuidV7.NewGuid(); var actor = Guid.NewGuid();
        var local = Entity(table, oldId, value, "local"); var server = Entity(table, newId, value, "server");
        var failed = OutboxMessage.Create(table, "insert", oldId, OutboxPayload.Serialize(local), actor);
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        { context.Add(local); context.Outbox.Add(failed); context.SaveChanges(); }
        var rest = new RecordingRestClient
        {
            Failure = batch => new SalonRestException(table, HttpStatusCode.Conflict, "23505", "duplicate " + value),
        };
        rest.ConflictRows[(table, key, value)] = Json(server);

        Assert.Equal(1, await new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest).PushPendingAsync());
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Equal(0, Count(db, table, "id", oldId));
        Assert.Equal(1, Count(db, table, "id", newId));
        var done = verify.Outbox.AsNoTracking().Single();
        Assert.Equal("done", done.Status); Assert.Equal(newId, done.RecordId); Assert.Null(done.ErrorMessage);
        Assert.DoesNotContain(oldId.ToString(), done.Payload, StringComparison.OrdinalIgnoreCase);
        Assert.Equal((table, key, value), Assert.Single(rest.Fetches));
        Assert.DoesNotContain(value, done.ToString());
    }

    [Fact(DisplayName = "BIL-07/SYN-09: a locally created customer phone conflict remaps and the cart follows the server id")]
    public async Task BIL07_SYN09_LocallyCreatedCustomerConflict_RemapRefreshesCart()
    {
        const string phone = "03211234567";
        using var db = _host.OpenInitialized("customer-vm-remap");
        var actor = UuidV7.NewGuid();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Staff.Add(new Staff(actor, null, "Owner", "owner", null, null,
                DateOnly.FromDateTime(Now.Date), null, true, Now, Now));
            context.SaveChanges();
        }
        var branch = Guid.NewGuid(); var device = Guid.NewGuid();
        using (var seed = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            seed.Branches.Add(new(branch, "Main", null, null, true, Now, Now));
            seed.Devices.Add(new(device, branch, "PC", "D1", "windows", true, false, Now, Now));
            seed.SaveChanges();
        }
        DeviceIdentityStore.Activate(db, device);
        var cart = new CartViewModel();
        var vm = new CustomerLookupViewModel(new LocalCustomerDirectory(db), cart, actor);
        var local = vm.CreateOrGet("Local Customer", phone);
        var server = UuidV7.NewGuid();
        var rest = new RecordingRestClient
        {
            Failure = _ => new SalonRestException("customers", HttpStatusCode.Conflict, "23505", "duplicate"),
        };
        rest.ConflictRows[("customers", "phone", phone)] = Json(Entity("customers", server, phone, "Server Customer"));

        Assert.Equal(1, await new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest).PushPendingAsync());
        vm.RefreshSelection();

        Assert.Equal(("customers", "phone", phone), Assert.Single(rest.Fetches));
        Assert.Equal(server, cart.CustomerId);
        Assert.Equal(server, vm.Selected!.Id);
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Null(verify.Customers.Find(local.Id));
        Assert.NotNull(verify.Customers.Find(server));
        var done = verify.Outbox.Single();
        Assert.Equal(("done", server), (done.Status, done.RecordId));
        Assert.Null(done.ErrorMessage);
    }

    [Fact(DisplayName = "SYN-09/SYN-04: merge updates every modelled customer reference and all unsent outbox ids")]
    public void SYN09_SYN04_CustomerMerge_UpdatesEveryReferenceAndOutboxState()
    {
        using var db = _host.OpenInitialized("merge"); var oldId = Guid.NewGuid(); var newId = Guid.NewGuid();
        var failed = SeedCustomerGraph(db, oldId, newId);
        var server = Json(Entity("customers", newId, "03211234567", "canonical"));
        ConflictIdRemapper.Remap(db, failed.Seq, "customers", oldId, server);

        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Null(context.Customers.Find(oldId)); Assert.Equal("old canonical", context.Customers.Find(newId)!.FullName);
        foreach (var reference in References(context, "customers"))
        {
            Assert.Equal(0, Count(db, reference.Table, reference.Column, oldId));
            Assert.True(Count(db, reference.Table, reference.Column, newId) > 0);
        }
        var parent = context.Outbox.AsNoTracking().Single(row => row.Seq == failed.Seq);
        Assert.Equal("done", parent.Status); Assert.Equal(newId, parent.RecordId);
        Assert.Equal("pending", context.Outbox.Single(row => row.Table == "bills").Status); // dependant is sendable
        Assert.Equal("dead", context.Outbox.Single(row => row.Table == "receivable_payments").Status); // other deaths stay dead
        foreach (var row in context.Outbox.AsNoTracking().Where(row => row.Status != "done"))
        {
            Assert.DoesNotContain(oldId.ToString(), row.Payload, StringComparison.OrdinalIgnoreCase);
            Assert.NotEqual(oldId, row.RecordId); Assert.NotEqual(oldId, row.DependsOn);
        }
    }

    [Fact(DisplayName = "SYN-09: FK-derived remap updates a composite-key dependent")]
    public void SYN09_CompositeKeyDependent_IsRemapped()
    {
        using var db = _host.OpenInitialized("composite"); var oldId = Guid.NewGuid(); var newId = Guid.NewGuid(); var package = Guid.NewGuid();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.AddRange(Entity("services", oldId, "Cut", "local"), new Package(package, "P", null, 10m, true, "local", null, Now, Now),
                new PackageItem(package, oldId, 1m)); context.SaveChanges();
        }
        ConflictIdRemapper.RemapEntity(db, "services", oldId, Json(Entity("services", newId, "Cut", "server")), null);
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Equal(newId, verify.PackageItems.Single().ServiceId); Assert.Null(verify.Services.Find(oldId));
    }

    [Theory(DisplayName = "SYN-09/SYN-03: thrown faults before commit roll back; after commit retry is a no-op")]
    [InlineData("references", false)]
    [InlineData("outbox", false)]
    [InlineData("server-row", false)]
    [InlineData("commit", false)]
    [InlineData("committed", true)]
    public void SYN09_SYN03_Faults_AreAtomicAndIdempotent(string point, bool committed)
    {
        var oldId = Guid.NewGuid(); var newId = Guid.NewGuid(); long seq;
        using (var db = _host.OpenInitialized(point))
        {
            var customer = Entity("customers", oldId, "03211234567", "local");
            using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            var row = OutboxMessage.Create("customers", "insert", oldId, OutboxPayload.Serialize(customer), Guid.NewGuid()) with { Status = "inflight" };
            context.Add(customer); context.Outbox.Add(row); context.SaveChanges(); seq = row.Seq;
            var json = Json(Entity("customers", newId, "03211234567", "server"));
            Assert.Throws<InvalidOperationException>(() => ConflictIdRemapper.Remap(db, seq, "customers", oldId, json,
                step => { if (step == point) throw new InvalidOperationException("injected"); }));
            using var check = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            Assert.Equal(!committed, check.Customers.Find(oldId) is not null);
            Assert.Equal(committed, check.Customers.Find(newId) is not null);
            Assert.Equal(committed ? "done" : "inflight", check.Outbox.Single().Status);
        }
        using var restarted = _host.Reopen(point);
        ConflictIdRemapper.Remap(restarted, seq, "customers", oldId, Json(Entity("customers", newId, "03211234567", "server")));
        ConflictIdRemapper.Remap(restarted, seq, "customers", oldId, Json(Entity("customers", newId, "03211234567", "server")));
        using var verify = new SalonDbContext(restarted.CreateContextOptions<SalonDbContext>());
        Assert.Null(verify.Customers.Find(oldId)); Assert.NotNull(verify.Customers.Find(newId));
        Assert.Equal("done", verify.Outbox.Single().Status);
        Assert.Equal(newId, verify.Outbox.Single().RecordId);
    }

    [Theory(DisplayName = "SYN-09: bill_no, bill_prefix and CNIC 23505 remain dead")]
    [InlineData("bills")]
    [InlineData("devices")]
    [InlineData("staff_private")]
    public async Task SYN09_OtherConflicts_AreNotRemapped(string table)
    {
        using var db = _host.OpenInitialized("dead-" + table); var actor = Guid.NewGuid();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        { context.Outbox.Add(OutboxMessage.Create(table, "insert", Guid.NewGuid(), "{}", actor)); context.SaveChanges(); }
        var rest = new RecordingRestClient { Failure = _ => new SalonRestException(table, HttpStatusCode.Conflict, "23505", "duplicate") };
        await new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest).PushPendingAsync();
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Equal("dead", verify.Outbox.Single().Status); Assert.Empty(rest.Fetches);
    }

    [Fact(DisplayName = "SYN-09: an already-pushed old id violates the conflict assumption without partial remap")]
    public void SYN09_DoneOldId_IsRejected()
    {
        using var db = _host.OpenInitialized("done-guard"); var oldId = Guid.NewGuid(); var newId = Guid.NewGuid();
        var customer = Entity("customers", oldId, "03211234567", "local");
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        var done = OutboxMessage.Create("customers", "insert", oldId, OutboxPayload.Serialize(customer), Guid.NewGuid()) with { Status = "done" };
        var failed = OutboxMessage.Create("customers", "insert", oldId, OutboxPayload.Serialize(customer), Guid.NewGuid());
        context.Add(customer); context.Outbox.AddRange(done, failed); context.SaveChanges();
        Assert.Throws<InvalidOperationException>(() => ConflictIdRemapper.Remap(db, failed.Seq, "customers", oldId,
            Json(Entity("customers", newId, "03211234567", "server"))));
        Assert.NotNull(context.Customers.Find(oldId)); Assert.Null(context.Customers.Find(newId));
        Assert.Equal("pending", context.Outbox.Single(row => row.Seq == failed.Seq).Status);
    }

    public void Dispose() => _host.Dispose();

    private static object Entity(string table, Guid id, string value, string name) => table switch
    {
        "customers" => new Customer(id, value, name, null, null, null, true, null, true, null, null, Now, Now),
        "products" => new Product(id, value, name, null, 10m, true, 0m, true, Now, Now),
        "service_categories" => new ServiceCategory(id, value, 0, true, Now, Now),
        "services" => new Service(id, null, value, 10m, null, true, "local", null, Now, Now),
        _ => throw new ArgumentOutOfRangeException(nameof(table)),
    };
    private static string Json(object entity) => JsonSerializer.Serialize(entity, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
    private static IEnumerable<(string Table, string Column)> References(SalonDbContext context, string table) =>
        context.Model.GetEntityTypes().SelectMany(entity => entity.GetForeignKeys())
            .Where(fk => fk.PrincipalEntityType.GetTableName() == table)
            .Select(fk => (fk.DeclaringEntityType.GetTableName()!, fk.Properties.Single().GetColumnName(StoreObjectIdentifier.Table(fk.DeclaringEntityType.GetTableName()!, null))!));

    private static long Count(LocalDatabase db, string table, string column, Guid id)
    {
        using var command = db.Connection.CreateCommand(); command.CommandText = $"select count(*) from \"{table}\" where \"{column}\"=$id;";
        command.Parameters.AddWithValue("$id", id); return (long)command.ExecuteScalar()!;
    }

    private static OutboxMessage SeedCustomerGraph(LocalDatabase db, Guid oldId, Guid newId)
    {
        var actor = Guid.NewGuid(); var branch = Guid.NewGuid(); var device = Guid.NewGuid(); var bill = Guid.NewGuid();
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        var oldCustomer = (Customer)Entity("customers", oldId, "03211234567", "local");
        var canonical = (Customer)Entity("customers", newId, "03211234567", "old canonical");
        context.AddRange(new Staff(actor, null, "Actor", "owner", null, null, DateOnly.FromDateTime(Now.Date), null, true, Now, Now),
            new Branch(branch, "B", null, null, true, Now, Now), new Device(device, branch, "D", "D1", "windows", true, false, Now, Now), oldCustomer, canonical,
            new Bill(bill, "S34-" + Guid.NewGuid().ToString("N"), branch, device, oldId, null, null, 10m, "none", 0m, 0m, 0m, 10m, "completed", null, null, null, null, Now, actor, Now),
            new ReceivablePayment(Guid.NewGuid(), oldId, bill, branch, device, "cash", 1m, null, null, Now, actor, Now),
            new ReceivableWriteoff(Guid.NewGuid(), oldId, bill, branch, device, 1m, "fixture", Now, actor, Now));
        var failed = OutboxMessage.Create("customers", "insert", oldId, OutboxPayload.Serialize(oldCustomer), actor) with { Status = "inflight" };
        context.Outbox.AddRange(failed,
            OutboxMessage.Create("bills", "insert", bill, $"{{\"id\":\"{bill}\",\"customer_id\":\"{oldId}\"}}", actor, failed.Id),
            OutboxMessage.Create("receivable_payments", "insert", Guid.NewGuid(), $"{{\"customer_id\":\"{oldId}\"}}", actor, failed.Id) with { Status = "dead" },
            OutboxMessage.Create("receivable_writeoffs", "insert", Guid.NewGuid(), $"{{\"customer_id\":\"{oldId}\"}}", actor, oldId) with { Status = "pending" });
        context.SaveChanges(); return failed;
    }
}
