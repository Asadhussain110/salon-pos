using System.Text.Json;
using System.Threading;
using Salon.Core;
using Salon.Data;
using Salon.Services.Checkout;
using Salon.ViewModels;
namespace Salon.Tests;
public sealed class CustomerDirectoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "SalonPos63bTests", Guid.NewGuid().ToString("N"));
    [Fact(DisplayName = "BIL-07: search trims, bounds, normalizes phone, treats wildcards literally and orders deterministically")]
    public void BIL07_Search_LocalMirrorRules()
    {
        using var db = Open("search");
        var exact = Customer("03211234567", "Zed");
        using (var context = Context(db))
        {
            context.Customers.AddRange(exact,
                Customer("03001234567", "100% Real"), Customer("03001234568", "1000 Real"),
                Customer("03001234569", "a_b"), Customer("03001234570", "axb"),
                Customer("03001234571", new string('x', 100)),
                Customer("03219999999", "Zed Inactive", false));
            context.Customers.AddRange(Enumerable.Range(0, 55)
                .Select(i => Customer($"03{i:D9}", $"Customer {i:D2}")));
            context.SaveChanges();
        }
        var directory = new LocalCustomerDirectory(db);
        foreach (var form in new[] { "+92 321-1234567", "0321 1234567", "3211234567", "923211234567", "00923211234567" })
            Assert.Equal(exact.Id, Assert.Single(directory.Search("  " + form + "  ")).Id);
        Assert.Equal("100% Real", Assert.Single(directory.Search("%")).FullName);
        Assert.Equal("a_b", Assert.Single(directory.Search("_")).FullName);
        Assert.Empty(directory.Search("%0300"));
        Assert.Empty(directory.Search("_0300"));
        Assert.Empty(directory.Search("' OR 1=1 --"));
        Assert.Equal(new[] { "100% Real", "1000 Real" }, directory.Search("real").Select(row => row.FullName));
        Assert.Empty(directory.Search("Zed Inactive"));
        Assert.NotEmpty(directory.Search(new string('x', 10_000)));
        Assert.Single(directory.Search("a", 1));
        Assert.Empty(directory.Search("a", 0));
        Assert.Empty(directory.Search("   "));
        Assert.Equal(LocalCustomerDirectory.MaxResults, directory.Search("customer", int.MaxValue).Count);
    }
    [Fact(DisplayName = "BIL-07/SEC-02: another salon database is never searched")]
    public void BIL07_Search_OtherSalonDatabaseInvisible()
    {
        using var first = Open("salon-a");
        using var second = Open("salon-b");
        const string phone = "03211234567";
        using (var a = Context(first)) { a.Customers.Add(Customer(phone, "Salon A")); a.SaveChanges(); }
        using (var b = Context(second)) { b.Customers.Add(Customer(phone, "Salon B")); b.SaveChanges(); }
        Assert.Equal("Salon A", Assert.Single(new LocalCustomerDirectory(first).Search(phone)).FullName);
        Assert.Equal("Salon B", Assert.Single(new LocalCustomerDirectory(second).Search(phone)).FullName);
    }
    [Fact(DisplayName = "BIL-07/D8: all Pakistani forms and non-PK phone deduplicate; invalid forms are PII-free")]
    public void BIL07_D8_Create_NormalizesAndDeduplicates()
    {
        using var db = Open();
        var actor = SeedActor(db);
        var directory = new LocalCustomerDirectory(db);
        var forms = new[] { "+92 321-1234567", "0321 1234567", "3211234567", "923211234567", "00923211234567" };
        var first = directory.CreateOrGet("  New\u0000   Customer  ", forms[0], actor);
        Assert.Equal("03211234567", first.Phone);
        Assert.Equal("New Customer", first.FullName);
        Assert.Equal('7', first.Id.ToString("D")[14]);
        foreach (var form in forms.Skip(1))
            Assert.Equal(first.Id, directory.CreateOrGet("Other Name", form, actor).Id);
        var international = directory.CreateOrGet("International", "+1 415-555-2671", actor);
        Assert.Equal("14155552671", international.Phone);
        var longName = directory.CreateOrGet(new string('n', 10_000), "03001234567", actor);
        Assert.Equal(LocalCustomerDirectory.MaxNameLength, longName.FullName.Length);
        foreach (var invalid in new[] { "", "abc", "0321-123", "+92 0321 1234567", "009203211234567", "1234567890123456" })
        {
            var error = Assert.Throws<BillValidationException>(() => { directory.CreateOrGet("Secret Name", invalid, actor); });
            Assert.DoesNotContain("Secret Name", error.Message);
            Assert.DoesNotContain("321", error.Message);
        }
        using var context = Context(db);
        Assert.Equal(3, context.Customers.Count());
        Assert.Equal(3, context.Outbox.Count());
    }
    [Fact(DisplayName = "BIL-07/SYN-01/SYN-02: create commits customer and outbox with actor/device provenance")]
    public void BIL07_SYN01_SYN02_WritePath_IsAtomicAndLocal()
    {
        using var db = Open();
        var (actor, branch, device) = SeedActorDevice(db);
        var directory = new LocalCustomerDirectory(db);
        var notifications = 0;
        db.BusinessWriteCommitted += () => notifications++;
        var created = directory.CreateOrGet("Atomic Customer", "03001234567", actor, device);
        using var context = Context(db);
        var row = Assert.Single(context.Customers);
        Assert.Equal((actor, device), (row.CreatedBy, row.DeviceId));
        Assert.Equal(branch, context.Devices.Single(item => item.Id == row.DeviceId).BranchId);
        var outbox = Assert.Single(context.Outbox);
        Assert.Equal(("customers", "insert", created.Id, actor), (outbox.Table, outbox.Op, outbox.RecordId, outbox.ActorStaffId));
        using var payload = JsonDocument.Parse(outbox.Payload);
        Assert.False(payload.RootElement.TryGetProperty("branch_id", out _));
        Assert.False(payload.RootElement.TryGetProperty("synced_at", out _));
        Assert.Equal(actor, payload.RootElement.GetProperty("created_by").GetGuid());
        Assert.Equal(device, payload.RootElement.GetProperty("device_id").GetGuid());
        Assert.Equal(1, notifications);
        Assert.False(db.IsWriteTransactionOpen);
        Assert.DoesNotContain("Atomic Customer", row.ToString());
        Assert.DoesNotContain("03001234567", row.ToString());
        Assert.DoesNotContain("Atomic Customer", outbox.ToString());
        Assert.DoesNotContain("03001234567", outbox.ToString());
    }
    [Fact(DisplayName = "BIL-07/SYN-01: a failure inside the customer transaction leaves neither row")]
    public void BIL07_SYN01_WriteFailure_RollsBackBothRows()
    {
        using var db = Open();
        var actor = SeedActor(db);
        var directory = new LocalCustomerDirectory(db);
        var error = Assert.ThrowsAny<Exception>(() =>
            { directory.CreateOrGet("Private Name", "03001234567", actor, Guid.NewGuid()); });
        using var context = Context(db);
        Assert.Empty(context.Customers);
        Assert.Empty(context.Outbox);
        Assert.DoesNotContain("Private Name", error.ToString());
        Assert.DoesNotContain("03001234567", error.ToString());
    }
    [Fact(DisplayName = "BIL-07: concurrent ViewModels creating one normalized phone produce one customer")]
    public async Task BIL07_ConcurrentViewModels_OneCustomer()
    {
        using var db = Open();
        var actor = SeedActor(db);
        var directory = new LocalCustomerDirectory(db);
        var firstCart = new CartViewModel();
        var secondCart = new CartViewModel();
        var firstVm = new CustomerLookupViewModel(directory, firstCart, actor);
        var secondVm = new CustomerLookupViewModel(directory, secondCart, actor);
        using var gate = new Barrier(2);
        var first = Task.Run(() => { gate.SignalAndWait(); return firstVm.CreateOrGet("First", "+92 321-1234567"); });
        var second = Task.Run(() => { gate.SignalAndWait(); return secondVm.CreateOrGet("Second", "00923211234567"); });
        var results = await Task.WhenAll(first, second);
        Assert.Equal(results[0].Id, results[1].Id);
        Assert.Equal(results[0].Id, firstCart.CustomerId);
        Assert.Equal(results[0].Id, secondCart.CustomerId);
        using var context = Context(db);
        Assert.Equal(1, context.Customers.Count());
        Assert.Equal(1, context.Outbox.Count());
    }
    [Theory(DisplayName = "BIL-07: walk-in is allowed only without credit and sharing")]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public void BIL07_WalkInRule(bool credit, bool sharing, bool expected)
    {
        Assert.Equal(expected, CheckoutRules.IsWalkInAllowed(credit, sharing));
        Assert.Equal(expected, CustomerRules.IsWalkInAllowed(credit, sharing));
    }
    [Fact(DisplayName = "BIL-07/SEC-05/SEC-06: escaped display and safe renderings keep personal data out")]
    public void BIL07_SEC05_SEC06_Privacy()
    {
        using var db = Open();
        var actor = SeedActor(db);
        var directory = new LocalCustomerDirectory(db);
        var created = directory.CreateOrGet("<script>alert(1)</script>", "03211234567", actor);
        Assert.Equal("&lt;script&gt;alert(1)&lt;/script&gt;", created.FullNameHtml);
        Assert.DoesNotContain(created.FullName, created.ToString());
        Assert.DoesNotContain(created.Phone, created.ToString());
        using var context = Context(db);
        var outbox = Assert.Single(context.Outbox);
        Assert.DoesNotContain(created.FullName, outbox.ToString());
        Assert.DoesNotContain(created.Phone, outbox.ToString());
    }
    private static Customer Customer(string phone, string name, bool active = true) =>
        new(Guid.NewGuid(), phone, name, null, null, null, true, null, active, null, null, Now, Now);
    private static Guid SeedActor(LocalDatabase db) => SeedActorDevice(db).Actor;
    private static Guid SeedOwner(LocalDatabase db)
    {
        var staff = new Staff(Guid.NewGuid(), null, "Owner", "owner", null, null,
            new DateOnly(2026, 1, 1), null, true, Now, Now);
        using var context = Context(db);
        context.Staff.Add(staff);
        context.SaveChanges();
        return staff.Id;
    }
    private static (Guid Actor, Guid Branch, Guid Device) SeedActorDevice(LocalDatabase db)
    {
        var actor = SeedOwner(db);
        var branch = new Branch(Guid.NewGuid(), "Main", null, null, true, Now, Now);
        var device = new Device(Guid.NewGuid(), branch.Id, "PC", "D1", "windows", true, false, Now, Now);
        using var context = Context(db);
        context.Branches.Add(branch);
        context.Devices.Add(device);
        context.SaveChanges();
        DeviceIdentityStore.Activate(db, device.Id);
        return (actor, branch.Id, device.Id);
    }
    private LocalDatabase Open(string name = "default") =>
        LocalDatabase.Open(Path.Combine(_dir, name + ".db"), Path.Combine(_dir, name + ".key"), new XorProtector());
    private static SalonDbContext Context(LocalDatabase db) => new(db.CreateContextOptions<SalonDbContext>());
    private sealed class XorProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(value => (byte)(value ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(value => (byte)(value ^ 0xa5)).ToArray();
    }
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
}
