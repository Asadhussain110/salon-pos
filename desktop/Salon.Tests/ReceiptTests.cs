using System.Text;
using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Services.Checkout;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed class ReceiptTests
{
    [Theory]
    [InlineData(58, 32)]
    [InlineData(80, 48)]
    public void BIL13_ColumnBoundary(int width, int columns)
    {
        var exact = new string('A', columns);
        var bytes = Encoding.ASCII.GetBytes("\x1b@" + exact + "\n" + exact + "\nB\n\n\n\x1dV\x00");
        Assert.Equal(bytes, EscPos.Receipt([exact, exact + "B"], width));
    }

    [Theory(DisplayName = "BIL-13/UXX-01/UXX-02/SEC-05: 58 and 80 mm golden ESC/POS bytes")]
    [InlineData(58, "ABCDEFGHIJKLMNOPQRSTUVWXYZ012345\n6789?\n")]
    [InlineData(80, "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789?\n")]
    public void BIL13_EscPosGolden(int width, string header)
    {
        var now = new DateTimeOffset(2026, 12, 16, 14, 5, 0, TimeSpan.Zero);
        var id = Guid.NewGuid();
        var bill = new Bill(id, "D1-000001", default, default, Guid.NewGuid(), "<Alex>", null,
            1200.50m, "amount", 100m, 100m, 99.50m, 1200m, "completed", null, null, null, null, now, null, default);
        var item = new BillItem(Guid.NewGuid(), id, default, default, "service", null, null, null,
            "Cut & wash", 2m, 650.25m, "amount", 100m, 100m, 1200.50m, null, 0, 0, 0, now, null, default);
        var payments = new[]
        {
            new BillPayment(Guid.NewGuid(), id, default, default, "cash", 200m, null, now, null, default),
            new BillPayment(Guid.NewGuid(), id, default, default, "credit", 1000m, null, now, null, default),
        };
        var settings = new SalonSettings(1, "pin", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789\u2603", "Thanks",
            "", true, 0, 0, now);
        var lines = ReceiptRenderer.Render(bill, [item], payments, settings, "Salon");
        var expected = "\x1b@" + header + "Bill D1-000001\n16/12/2026 07:05 PM\n<Alex>\n"
            + "2 x Cut & wash\nPKR 650.25 each = PKR 1,200.50\nLine discount: PKR 100\n"
            + "Subtotal: PKR 1,200.50\nBill discount: PKR 100\nTax: PKR 99.50\nTotal: PKR 1,200\n"
            + "cash: PKR 200\ncredit: PKR 1,000\nCredit on this bill: PKR 1,000\nThanks\n\n\n\x1dV\x00";
        Assert.Equal(Encoding.ASCII.GetBytes(expected), EscPos.Receipt(lines, width));
        var cancelled = bill with { Status = "void", VoidedAt = now.AddHours(6), VoidReason = "sensitive" };
        var voidLines = ReceiptRenderer.Render(cancelled, [item], payments, settings, "Salon");
        var voidBytes = expected.Replace("Bill D1-000001\n", "Bill D1-000001\nVOID 17/12/2026\n");
        Assert.Equal(Encoding.ASCII.GetBytes(voidBytes), EscPos.Receipt(voidLines, width));
        Assert.Contains("&lt;Alex&gt;", ReceiptRenderer.Html(lines));
        Assert.Contains("Cut &amp; wash", ReceiptRenderer.Html(lines));
    }
}

public sealed partial class CheckoutSaveTests
{
    [Fact(DisplayName = "BIL-14/LIC-08: cash save opens once and only when configured")]
    public void BIL14_CashPulseAfterCommit()
    {
        using var db = Open("drawer-cash"); var f = Seed(db);
        var drawer = new RecordingDrawer();
        var enabled = false;
        var service = new DrawerService(db, drawer, () => enabled, () => true);
        new CheckoutSaveService(db, drawer: service).Save(Vm(Cart(f)), f.Actor);
        Assert.Equal(0, drawer.Opens);
        enabled = true;
        var vm = Vm(Cart(f));
        drawer.OnOpen = () => { using var persisted = Context(db); Assert.Equal(2, persisted.Bills.Count()); };
        var save = new CheckoutSaveService(db, drawer: service);
        Assert.False(save.Save(vm, f.Actor).AlreadySaved);
        Assert.True(save.Save(vm, f.Actor).AlreadySaved);
        Assert.Equal(1, drawer.Opens);
    }

    [Theory(DisplayName = "BIL-14: manual drawer checks the stored role and audits allowed opens")]
    [InlineData("helper", false)]
    [InlineData("manager", true)]
    [InlineData("owner", true)]
    public void BIL14_ManualDrawerRole(string role, bool allowed)
    {
        using var db = Open("drawer-manual"); var f = Seed(db);
        using var context = Context(db);
        Assert.Equal(1, context.Database.ExecuteSqlInterpolated($"update staff set role = {role} where id = {f.Actor}"));
        var drawer = new RecordingDrawer();
        var service = new DrawerService(db, drawer, () => true, () => true);
        Assert.Equal(allowed, service.OpenManually(f.Actor));
        Assert.Equal(allowed ? 1 : 0, drawer.Opens);
        Assert.Equal(allowed ? 1 : 0, context.DrawerOpens.Count());
    }

    [Fact(DisplayName = "BIL-13/LIC-08/SYN-01: reprints log each attempt and thermal flag blocks output")]
    public void BIL13_ReprintLogsAndGate()
    {
        using var db = Open("reprint"); var f = Seed(db);
        var result = new CheckoutSaveService(db).Save(Vm(Cart(f)), f.Actor);
        using var context = Context(db);
        var printer = new RecordingPrinter();
        var service = new ReceiptActions(db, () => false);
        service.Print(result.BillId, f.Actor, printer, thermal: false);
        service.Print(result.BillId, f.Actor, printer, thermal: false);
        Assert.Throws<CheckoutSaveException>(() => service.Print(result.BillId, f.Actor, printer, thermal: true));
        Assert.Equal(2, printer.Prints);
        var parent = context.Outbox.Single(row => row.Table == "bills");
        Assert.Equal(2, context.BillShares.Count(row => row.Channel == "print" && row.ToAddress == null));
        Assert.Equal(2, context.Outbox.Count(row => row.Table == "bill_shares" && row.DependsOn == parent.Id));
    }

    private sealed class RecordingDrawer(Action? onOpen = null) : IDrawer
    {
        public int Opens { get; private set; }
        public Action? OnOpen { get; set; } = onOpen;
        public void Open() { OnOpen?.Invoke(); Opens++; }
    }

    private sealed class RecordingPrinter : IReceiptPrinter
    {
        public int Prints { get; private set; }
        public void Print(IReadOnlyList<string> lines) { Assert.NotEmpty(lines); Prints++; }
    }
}
