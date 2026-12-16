using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Services.Checkout;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    [Fact(DisplayName = "BIL-12/BIL-07/SEC-05: share encodes template and audits without recipient data")]
    public void BIL12_ShareSavedBill()
    {
        using var db = Open("share"); var f = Seed(db);
        using var context = Context(db);
        context.Customers.Update(context.Customers.AsNoTracking().Single() with { Email = "guest+test@example.com" });
        context.SalonSettings.Add(new SalonSettings(1, "pin", null, null,
            "{salon} & {bill_no} # {services}: PKR {total}", true, 0, 0, Now));
        context.SaveChanges();
        var cart = Cart(f);
        var result = new CheckoutSaveService(db).Save(Vm(cart), f.Actor);
        var link = new RecordingLink();
        var actions = new ReceiptActions(db, () => false);
        actions.Share(result.BillId, f.Actor, BillShareChannel.WhatsApp, link);
        Assert.Equal("https://wa.me/923001234567?text=Salon%20%26%20D1-000001%20%23%20Haircut%3A%20PKR%201%2C000", link.Value);
        actions.Share(result.BillId, f.Actor, BillShareChannel.Email, link);
        Assert.Equal("mailto:guest%2Btest@example.com?subject=Bill%20D1-000001&body=Salon%20%26%20D1-000001%20%23%20Haircut%3A%20PKR%201%2C000", link.Value);
        Assert.Equal(new[] { "email", "whatsapp" }, context.BillShares.Select(row => row.Channel).Order().ToArray());
        Assert.All(context.BillShares, row => Assert.Null(row.ToAddress));
        Assert.All(context.Outbox.Where(row => row.Table == "bill_shares"), row =>
        {
            Assert.DoesNotContain("03001234567", row.Payload);
            Assert.DoesNotContain("guest", row.Payload);
            Assert.DoesNotContain("Private Customer", row.Payload);
        });
        Assert.Equal(2, context.Outbox.Count(row => row.Table == "bill_shares"));

        cart.SetCustomer(null);
        var walkIn = new CheckoutSaveService(db).Save(Vm(cart), f.Actor);
        Assert.Throws<CheckoutSaveException>(() => actions.Share(walkIn.BillId, f.Actor, BillShareChannel.WhatsApp, link));
        Assert.Equal(2, link.Opens);
        Assert.Equal(2, context.BillShares.Count());
    }

    [Fact(DisplayName = "BIL-12/SYN-01: share is unavailable when the atomic audit insert rolls back")]
    public void BIL12_ShareRollback()
    {
        using var db = Open("share-rollback"); var f = Seed(db);
        var bill = new CheckoutSaveService(db).Save(Vm(Cart(f)), f.Actor);
        using var context = Context(db);
        context.Database.ExecuteSqlRaw("""
            create trigger reject_share before insert on outbox
            when NEW."table" = 'bill_shares' begin select raise(abort, 'fixture'); end;
            """);
        var link = new RecordingLink();
        Assert.Throws<CheckoutSaveException>(() =>
            new ReceiptActions(db, () => false).Share(bill.BillId, f.Actor, BillShareChannel.WhatsApp, link));
        Assert.Equal(0, link.Opens);
        Assert.Empty(context.BillShares);
        Assert.DoesNotContain(context.Outbox, row => row.Table == "bill_shares");
    }

    [Theory(DisplayName = "BIL-15/LIC-08/SEC-05: keyboard barcode is bounded, literal and role-gated")]
    [InlineData("helper", BarcodeResult.Unknown)]
    [InlineData("manager", BarcodeResult.OfferCreate)]
    [InlineData("owner", BarcodeResult.OfferCreate)]
    public void BIL15_Barcode(string role, BarcodeResult missing)
    {
        using var db = Open("barcode"); var f = Seed(db);
        using var context = Context(db);
        context.Database.ExecuteSqlInterpolated($"update staff set role = {role} where id = {f.Actor}");
        var product = new Product(Guid.NewGuid(), "000123", "Shampoo", null, 850m, true, 0m, true, Now, Now);
        context.Products.Add(product);
        context.SaveChanges();
        var flags = new Dictionary<string, bool>();
        var barcode = new CheckoutBarcode(db, () => Salon.Core.FeatureFlags.IsEnabled(flags, Salon.Core.FeatureFlags.Barcode));
        var cart = new CartViewModel();
        Assert.Equal(BarcodeResult.Disabled, barcode.Submit(cart, f.Actor, "000123"));
        flags["barcode"] = true;
        Assert.Equal(BarcodeResult.Invalid, barcode.Submit(cart, f.Actor, new string('x', 129)));
        Assert.Equal(BarcodeResult.Invalid, barcode.Submit(cart, f.Actor, "000\r123"));
        Assert.Equal(missing, barcode.Submit(cart, f.Actor, "' OR 1=1 --"));
        Assert.Empty(cart.Snapshot.Lines);
        Assert.Equal(BarcodeResult.Added, barcode.Submit(cart, f.Actor, " 000123 "));
        Assert.Equal(product.Id, Assert.Single(cart.Snapshot.Lines).ProductId);
    }

    private sealed class RecordingLink : IBillLinkLauncher
    {
        public string? Value { get; private set; }
        public int Opens { get; private set; }
        public void Open(string uri) { Value = uri; Opens++; }
    }
}
