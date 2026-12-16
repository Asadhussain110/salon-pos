using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    [Fact(DisplayName = "BIL-15/BIL-16/SEC-05/SYN-01: literal barcode creates once and queues only writable fields")]
    public void BIL15_BIL16_SEC05_ProductDuplicateReturnsExisting()
    {
        using var db = Open("product-create");
        var f = Seed(db);
        var cart = new CartViewModel();
        var barcode = new CheckoutBarcode(db, () => true);
        const string code = "' OR 1=1 --";
        var first = barcode.Scan(cart, f.Actor, $" {code} ", () => true).Create!;
        Assert.Equal(code, first.Barcode);
        first.Name = "  <Retail>\0 shampoo ";
        first.SalePrice = "1000.00";
        Assert.True(first.TrySave());

        // Simulate a form opened on another scan that completes after the first form.
        var duplicate = new CreateProductViewModel(db, cart, f.Actor, code, () => true, TimeProvider.System)
            { Name = "Different", SalePrice = "22" };
        Assert.True(duplicate.TrySave());
        using var context = Context(db);
        var saved = Assert.Single(context.Products);
        Assert.Equal(7, saved.Id.Version);
        Assert.Equal((code, "<Retail> shampoo", 1000m), (saved.Barcode, saved.Name, saved.SalePrice));
        Assert.Equal(((string?)null, true, 0m, true), (saved.Category, saved.TrackStock, saved.ReorderLevel, saved.IsActive));
        Assert.All(cart.Snapshot.Lines, line =>
        {
            Assert.Equal(((Guid?)saved.Id, 1000m), (line.ProductId, line.UnitPrice));
            Assert.Equal("&lt;Retail&gt; shampoo", line.DescriptionHtml);
        });
        var queued = Assert.Single(context.Outbox);
        Assert.Equal(("products", "insert", f.Actor, saved.Id), (queued.Table, queued.Op, queued.ActorStaffId, queued.RecordId));
        using var payload = JsonDocument.Parse(queued.Payload);
        Assert.Equal(new[] { "barcode", "id", "name", "sale_price" },
            payload.RootElement.EnumerateObject().Select(p => p.Name).Order().ToArray());
    }

    [Theory(DisplayName = "BIL-15/SEC-05/LIC-08: role, departure, flag and write gate are checked locally")]
    [InlineData("helper", false, true, true, false)]
    [InlineData("manager", false, true, true, true)]
    [InlineData("owner", false, true, true, true)]
    [InlineData("owner", true, true, true, false)]
    [InlineData("manager", false, false, true, false)]
    [InlineData("manager", false, true, false, false)]
    public void BIL15_SEC05_LIC08_ProductRole(string role, bool departed, bool enabled, bool writable, bool allowed)
    {
        using var db = Open("product-role");
        var f = Seed(db);
        using var context = Context(db);
        context.Database.ExecuteSqlInterpolated($"update staff set role = {role}, left_on = {(departed ? "2026-12-01" : null)} where id = {f.Actor}");
        var barcode = new CheckoutBarcode(db, () => enabled);
        var cart = new CartViewModel();
        var scan = barcode.Scan(cart, f.Actor, "retail", () => writable);
        Assert.Equal(allowed, scan.Create is not null);
        if (role == "helper") Assert.Equal("Product not found, ask a manager", scan.Message);
        var form = scan.Create ?? new CreateProductViewModel(db, cart, f.Actor, "retail",
            () => enabled && writable, TimeProvider.System);
        form.Name = "Retail";
        form.SalePrice = "123.45";
        Assert.Equal(allowed, form.TrySave());
        Assert.Equal(allowed ? 1 : 0, context.Products.Count());
        Assert.Equal(allowed ? 1 : 0, context.Outbox.Count());
    }

    [Theory(DisplayName = "BIL-15/SEC-05/SYN-01: invalid values and an outbox fault leave no local product")]
    [InlineData("0")]
    [InlineData("1.001")]
    [InlineData("10000000000")]
    [InlineData("1.00")]
    public void BIL15_SEC05_SYN01_ProductValidationAndRollback(string price)
    {
        using var db = Open("product-validation");
        var f = Seed(db);
        using var context = Context(db);
        context.Database.ExecuteSqlRaw("""
            create trigger reject_product before insert on outbox
            when NEW."table" = 'products' begin select raise(abort, 'fixture'); end;
            """);
        var cart = new CartViewModel();
        var form = new CreateProductViewModel(db, cart, f.Actor, "code", () => true, TimeProvider.System)
            { Name = "Retail", SalePrice = price };
        Assert.False(form.TrySave());
        Assert.Equal(price == "1.00" ? "Product could not be saved on this PC." :
            "Enter a sale price above zero with at most two decimal places.", form.Message);
        Assert.Empty(context.Products);
        Assert.Empty(context.Outbox);
        Assert.Empty(cart.Snapshot.Lines);
    }

    [Fact(DisplayName = "BIL-15/BIL-16/SYN-09: offline product conflict remaps the open cart and saved bill line")]
    public async Task BIL15_BIL16_SYN09_OfflineProductCartFollowsRemap()
    {
        using var db = Open("product-remap");
        var f = Seed(db);
        var cart = new CartViewModel();
        var barcode = new CheckoutBarcode(db, () => true);
        var form = barcode.Scan(cart, f.Actor, "BC-REMAP", () => true).Create!;
        form.Name = "Retail";
        form.SalePrice = "1000";
        Assert.True(form.TrySave());
        var line = Assert.Single(cart.Snapshot.Lines);
        var checkout = Vm(cart);
        var saved = new CheckoutSaveService(db).Save(checkout, f.Actor);
        var server = new Product(Guid.NewGuid(), form.Barcode, "Canonical", null, 1500m, true, 0m, true, Now, Now);
        var rest = new RecordingRestClient
        {
            Failure = batch => batch.Table == "products"
                ? new SalonRestException("products", HttpStatusCode.Conflict, "23505", "duplicate") : null,
        };
        rest.ConflictRows[("products", "barcode", form.Barcode)] = OutboxPayload.Serialize(server);

        var clock = new FixedTimeProvider(Now);
        var worker = new OutboxPushWorker(db, new FakeActorSessions().Add(f.Actor), rest, clock);
        using (var wait = Context(db))
        {
            var product = wait.Outbox.AsNoTracking().Single(row => row.Table == "products");
            wait.Outbox.Update(product with { NextAttemptAt = Now.AddMinutes(1) });
            wait.SaveChanges();
        }
        Assert.True(await worker.PushPendingAsync() > 0);
        Assert.DoesNotContain(rest.Batches, batch => batch.Table == "bill_items");
        clock.Now = Now.AddMinutes(2);
        Assert.True(await worker.PushPendingAsync() > 0);
        var itemBatch = Assert.Single(rest.Batches, batch => batch.Table == "bill_items");
        using var itemPayload = JsonDocument.Parse(Assert.Single(itemBatch.Payloads));
        Assert.Equal(server.Id, itemPayload.RootElement.GetProperty("product_id").GetGuid());
        barcode.RefreshProductIds(cart);

        Assert.Equal(("products", "barcode", form.Barcode), Assert.Single(rest.Fetches));
        Assert.Equal(line with { ProductId = server.Id }, Assert.Single(cart.Snapshot.Lines));
        Assert.Single(checkout.Payments);
        using var context = Context(db);
        Assert.Equal(server.Id, Assert.Single(context.Products).Id);
        Assert.Equal(server.Id, context.BillItems.Single(row => row.BillId == saved.BillId).ProductId);
    }
}
