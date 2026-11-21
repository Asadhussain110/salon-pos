using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Salon.Data;

namespace Salon.Tests;

public sealed class DeviceAndBillNumberTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SalonPosDeviceTests", Guid.NewGuid().ToString("N"));
    private string DatabasePath([CallerMemberName] string name = "") => Path.Combine(_directory, name + ".db");
    private string KeyPath([CallerMemberName] string name = "") => Path.Combine(_directory, name + ".key");
    private LocalDatabase Open([CallerMemberName] string name = "") =>
        LocalDatabase.Open(DatabasePath(name), KeyPath(name), new FakeKeyProtector());

    [Fact(DisplayName = "BIL-11: device identity loads the replicated row and fails closed when it is missing, revoked or changed")]
    public void BIL11_DeviceIdentity_LoadsAndFailsClosed()
    {
        using var db = Open();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            context.Database.EnsureCreated();
        var branchId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();

        Assert.Throws<DeviceIdentityException>(() => DeviceIdentityStore.Activate(db, deviceId));

        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Branches.Add(Branch(branchId));
            context.Devices.Add(Device(deviceId, branchId, "D1"));
            context.SaveChanges();
        }

        var identity = DeviceIdentityStore.Activate(db, deviceId);
        Assert.Equal(new DeviceIdentity(deviceId, branchId, "D1"), identity);
        Assert.Equal(identity, DeviceIdentityStore.GetRequired(db));

        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            var device = context.Devices.Single(row => row.Id == deviceId);
            context.ChangeTracker.Clear();
            context.Devices.Update(device with { IsRevoked = true, UpdatedAt = DateTimeOffset.UtcNow });
            context.SaveChanges();
        }
        Assert.Throws<DeviceIdentityException>(() => DeviceIdentityStore.GetRequired(db));

        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            var device = context.Devices.Single(row => row.Id == deviceId);
            context.ChangeTracker.Clear();
            context.Devices.Update(device with { IsRevoked = false, BillPrefix = "D9", UpdatedAt = DateTimeOffset.UtcNow });
            context.SaveChanges();
        }
        Assert.Throws<DeviceIdentityException>(() => DeviceIdentityStore.GetRequired(db));

        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            var local = context.LocalDevices.Single();
            Assert.Equal((Singleton: 1, Device: deviceId, Branch: branchId, Prefix: "D1"),
                (local.Id, local.DeviceId, local.BranchId, local.BillPrefix));
        }
    }

    [Fact(DisplayName = "BIL-11: device identity rejects a prefix outside the SQL format")]
    public void BIL11_DeviceIdentity_RejectsInvalidPrefix()
    {
        using var db = Open();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            context.Database.EnsureCreated();
        var branchId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Branches.Add(Branch(branchId));
            context.Devices.Add(Device(deviceId, branchId, "d1"));
            context.SaveChanges();
        }

        Assert.Throws<DeviceIdentityException>(() => DeviceIdentityStore.Activate(db, deviceId));
        Assert.False(BillNumbers.IsValidPrefix("D1234567"));
        Assert.True(BillNumbers.IsValidPrefix("D1"));
    }

    [Fact(DisplayName = "BIL-11: bill numbers are prefix plus zero-padded counter and continue across reopen")]
    public void BIL11_BillNumbers_FormatAndContinueAcrossReopen()
    {
        Assert.Equal("D1-000001", BillNumbers.Format("D1", 1));
        Assert.Equal("D1-000123", BillNumbers.Format("D1", 123));
        Assert.Equal("D1-999999", BillNumbers.Format("D1", 999_999));
        Assert.Equal("D1-1000000", BillNumbers.Format("D1", 1_000_000));
        Assert.Throws<ArgumentException>(() => BillNumbers.Format("d1", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => BillNumbers.Format("D1", 0));

        var branchId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        using (var db = Open())
        {
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                context.Database.EnsureCreated();
                context.Branches.Add(Branch(branchId));
                context.Devices.Add(Device(deviceId, branchId, "D1"));
                context.SaveChanges();
            }
            DeviceIdentityStore.Activate(db, deviceId);
            Assert.Equal("D1-000001", BillNumberCounter.Next(db));
            Assert.Equal("D1-000002", BillNumberCounter.Next(db));
        }

        using (var reopened = Open())
        {
            Assert.Equal("D1-000003", BillNumberCounter.Next(reopened));
            using var context = new SalonDbContext(reopened.CreateContextOptions<SalonDbContext>());
            Assert.Equal(3, context.BillCounters.Single().LastNumber);
            Assert.Empty(context.Outbox);
        }
    }

    [Fact(DisplayName = "BIL-11/F39: abandoned checkout burns its committed number and never reuses it")]
    public void BIL11_AbandonedCheckout_BurnsNumber_AndNeverReusesIt()
    {
        using var db = Open();
        var branchId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Branches.Add(Branch(branchId));
            context.Devices.Add(Device(deviceId, branchId, "D1"));
            context.Staff.Add(new Staff(actor, null, "Owner", "owner", null, null,
                new DateOnly(2026, 1, 1), null, true, Now, Now));
            context.SaveChanges();
        }
        DeviceIdentityStore.Activate(db, deviceId);

        var burned = BillNumberCounter.Next(db); // ADR-003: counter commit precedes the write transaction.
        Assert.Equal("D1-000001", burned);
        using (var checkout = LocalWriteSession.Begin(db, actor))
        {
            var bill = new Bill(Guid.NewGuid(), burned, branchId, deviceId, null, null, null,
                100m, "none", 0m, 0m, 0m, 100m, "completed", null, null, null, null, Now, actor, Now);
            checkout.Add(bill, "bills", "insert", bill.Id);
            // Simulated kill/failure: Dispose rolls back bill + outbox because Commit is never called.
        }

        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            Assert.Empty(context.Bills);
            Assert.Empty(context.Outbox);
        }
        Assert.Equal("D1-000002", BillNumberCounter.Next(db));
    }

    [Fact(DisplayName = "BIL-11/SYN-08: concurrent callers get distinct numbers and never reuse one")]
    public async Task BIL11_SYN08_ConcurrentCallersGetDistinctNumbers()
    {
        var branchId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        using var first = Open();
        using (var context = new SalonDbContext(first.CreateContextOptions<SalonDbContext>()))
        {
            context.Database.EnsureCreated();
            context.Branches.Add(Branch(branchId));
            context.Devices.Add(Device(deviceId, branchId, "D1"));
            context.SaveChanges();
        }
        DeviceIdentityStore.Activate(first, deviceId);
        using var second = LocalDatabase.Open(DatabasePath(), KeyPath(), new FakeKeyProtector());

        using var start = new ManualResetEventSlim(false);
        var tasks = new[] { first, second }.Select(db => Task.Run(() =>
        {
            start.Wait();
            return Enumerable.Range(0, 10).Select(_ => BillNumberCounter.Next(db)).ToArray();
        })).ToArray();
        start.Set();
        var numbers = (await Task.WhenAll(tasks)).SelectMany(value => value).ToArray();

        Assert.Equal(20, numbers.Length);
        Assert.Equal(20, numbers.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(Enumerable.Range(1, 20).Select(number => $"D1-{number:D6}").OrderBy(value => value, StringComparer.Ordinal),
            numbers.OrderBy(value => value, StringComparer.Ordinal));
        Assert.Equal("D1-000021", BillNumberCounter.Next(first));
    }

    [Fact(DisplayName = "BIL-11/SYN-08: two device prefixes keep independent counters with no collision")]
    public void BIL11_SYN08_PrefixCountersAreIndependent()
    {
        using var db = Open();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            context.Database.EnsureCreated();
        var branchId = Guid.NewGuid();
        var firstDevice = Guid.NewGuid();
        var secondDevice = Guid.NewGuid();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Branches.Add(Branch(branchId));
            context.Devices.Add(Device(firstDevice, branchId, "D1"));
            context.Devices.Add(Device(secondDevice, branchId, "D2"));
            context.SaveChanges();
        }

        DeviceIdentityStore.Activate(db, firstDevice);
        Assert.Equal("D1-000001", BillNumberCounter.Next(db));
        DeviceIdentityStore.Activate(db, secondDevice);
        Assert.Equal("D2-000001", BillNumberCounter.Next(db));
        DeviceIdentityStore.Activate(db, firstDevice);
        Assert.Equal("D1-000002", BillNumberCounter.Next(db));

        using var context2 = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Equal(new[] { "D1", "D2" }, context2.BillCounters.OrderBy(row => row.Prefix).Select(row => row.Prefix));
        Assert.Empty(context2.Outbox);
    }

    [Fact(DisplayName = "BIL-11: the counter fails closed before activation and leaves no counter row")]
    public void BIL11_CounterFailsClosedWithoutIdentity()
    {
        using var db = Open();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            context.Database.EnsureCreated();

        Assert.Throws<DeviceIdentityException>(() => BillNumberCounter.Next(db));
        using var loaded = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Empty(loaded.BillCounters);
    }

    private static DateTimeOffset Now => new(2026, 11, 21, 10, 0, 0, TimeSpan.Zero);
    private static Branch Branch(Guid id) => new(id, "Main Branch", null, null, true, Now, Now);
    private static Device Device(Guid id, Guid branchId, string prefix, bool revoked = false) =>
        new(id, branchId, "Front desk PC", prefix, "windows", true, revoked, Now, Now);

    private sealed class FakeKeyProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(value => (byte)(value ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(value => (byte)(value ^ 0xa5)).ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
