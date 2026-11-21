using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Data;

namespace Salon.Tests;

public sealed class RemainingEntityTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SalonPosRemainingEntityTests", Guid.NewGuid().ToString("N"));

    [Fact(DisplayName = "SEC-03: every remaining D4 entity round-trips through the encrypted local DB")]
    public void SEC03_RemainingEntities_RoundTrip_ThroughEncryptedDb()
    {
        using var db = Open();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Database.EnsureCreated();
            Seed(context);
        }

        using var loaded = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Equal("42101-1234567-1".Replace("-", ""), loaded.StaffPrivate.Single().Cnic);
        Assert.Equal(new TimeOnly(9, 30), loaded.StaffSchedule.Single().ExpectedArrival);
        Assert.Equal("sick", loaded.StaffLeaves.Single().Kind);
        Assert.Equal(200m, loaded.ReceivablePayments.Single().Amount);
        Assert.Equal("uncollectable", loaded.ReceivableWriteoffs.Single().Reason);
        Assert.Equal("bank_transfer", loaded.PayablePayments.Single().Method);
        Assert.Equal(900m, loaded.Purchases.Single().TotalAmount);
        Assert.Equal(3m, loaded.PurchaseItems.Single().Quantity);
        Assert.Equal(3m, loaded.StockMovements.Single().QuantityChange);
        Assert.Equal("fingerprint", loaded.AttendanceLogs.Single().Method);
        Assert.Equal(500m, loaded.StaffAdvances.Single().Amount);
    }

    [Fact(DisplayName = "SEC-06: staff_private never exposes CNIC or pin_hash and display uses Slice 1 masking")]
    public void SEC06_StaffPrivate_SafeOutput_MasksCnic_AndOmitsPinHash()
    {
        const string cnic = "4210112345671";
        const string pinHash = "$2a$12$private-pin-hash";
        var entity = new StaffPrivate(Guid.NewGuid(), cnic, pinHash, 0, null, null, null, DateTimeOffset.UtcNow);

        var entityText = entity.ToString();
        var logOutput = $"staff_private={entity}";
        var display = entity.ToDisplay();

        Assert.DoesNotContain(cnic, entityText);
        Assert.DoesNotContain(pinHash, entityText);
        Assert.DoesNotContain(cnic, logOutput);
        Assert.DoesNotContain(pinHash, logOutput);
        Assert.Equal("*********5671", display.MaskedCnic);
        Assert.DoesNotContain(cnic, display.ToString());
        Assert.DoesNotContain(pinHash, display.ToString());
    }

    private LocalDatabase Open() => LocalDatabase.Open(
        Path.Combine(_directory, "remaining.db"),
        Path.Combine(_directory, "remaining.key"),
        new FakeKeyProtector());

    private static void Seed(SalonDbContext context)
    {
        var now = DateTimeOffset.UtcNow;
        var staffId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var purchaseId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();

        // Principals first: with the /sql/02 foreign keys now real in the local schema, every
        // seeded child must reference rows that exist (suppliers/ledger stay FK-free locally
        // because those principals are never replicated).
        context.AddRange(
            new Staff(staffId, null, "Sana Ali", "helper", null, null, new DateOnly(2026, 1, 1), null, true, now, now),
            new Branch(branchId, "Main Branch", null, null, true, now, now),
            new Device(deviceId, branchId, "Front desk PC", "D1", "windows", true, false, now, now),
            new Customer(customerId, "03211234567", "Sana", null, null, null, false, null, true, deviceId, staffId, now, now),
            new Bill(billId, "D1-000001", branchId, deviceId, customerId, "Sana", "03211234567",
                300m, "none", 0m, 0m, 0m, 300m, "completed", null, null, null, null, now, staffId, now),
            new Product(productId, null, "Shampoo", null, 300m, true, 0m, true, now, now),
            new Purchase(purchaseId, branchId, deviceId, Guid.NewGuid(), "INV-1", 900m, null, now, staffId, now),
            new Expense(expenseId, branchId, deviceId, "5600", "Tea", 100m, "paid", "cash", null, null, now, staffId, now),
            new StaffPrivate(staffId, "4210112345671", "$2a$12$hash", 1, null, "Lahore", "03001234567", now),
            new StaffSchedule(staffId, 1, false, new TimeOnly(9, 30), new TimeOnly(18, 0), 10, now),
            new StaffLeave(Guid.NewGuid(), staffId, new DateOnly(2026, 11, 20), "sick", "fever", staffId, now),
            new ReceivablePayment(Guid.NewGuid(), customerId, billId, branchId, deviceId, "cash", 200m, null, "part payment", now, staffId, now),
            new ReceivableWriteoff(Guid.NewGuid(), customerId, billId, branchId, deviceId, 50m, "uncollectable", now, staffId, now),
            new PurchaseItem(Guid.NewGuid(), purchaseId, branchId, deviceId, productId, "Shampoo", "stock", 3m, 300m, 900m, now, staffId, now),
            new PayablePayment(Guid.NewGuid(), expenseId, null, branchId, deviceId, 100m, "bank_transfer", "TX-1", null, now, staffId, now),
            new StockMovement(Guid.NewGuid(), branchId, deviceId, productId, 3m, "purchase", "purchase", purchaseId, null, now, staffId, now),
            new AttendanceLog(Guid.NewGuid(), staffId, branchId, deviceId, "in", "fingerprint", "READER-1", null, now, staffId, now),
            new StaffAdvance(Guid.NewGuid(), staffId, branchId, deviceId, 500m, "cash", null, now, staffId, now));
        context.SaveChanges();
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
