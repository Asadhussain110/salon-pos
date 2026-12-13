using Salon.Core;
using Salon.Data;
using Salon.Services.Checkout;
using Salon.ViewModels;
using CorePackageItem = Salon.Core.PackageItem;
using DataPackageItem = Salon.Data.PackageItem;
namespace Salon.Tests;
public sealed class CheckoutViewModelTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "SalonPos62Tests", Guid.NewGuid().ToString("N"));
    [Fact(DisplayName = "BIL-01/UXX-03: active local-mirror services group by category, products separate, inactive hidden, states")]
    public async Task BIL01_LocalCatalogue_ActiveGroupedAndSearched()
    {
        using var db = Open();
        var hair = Guid.NewGuid(); var skin = Guid.NewGuid(); var old = Guid.NewGuid(); var haircut = Guid.NewGuid();
        using (var context = Context(db))
        {
            context.ServiceCategories.AddRange(
                new ServiceCategory(hair, "Hair", 1, true, Now, Now),
                new ServiceCategory(skin, "Skin", 2, true, Now, Now),
                new ServiceCategory(old, "Old", 3, false, Now, Now));
            context.Services.AddRange(
                new Service(haircut, hair, "Haircut", 1500m, 30, true, "owner", null, Now, Now),
                new Service(Guid.NewGuid(), hair, "<script>alert(1)</script>", 100m, null, true, "owner", null, Now, Now),
                new Service(Guid.NewGuid(), hair, "Off", 1m, null, false, "owner", null, Now, Now),
                new Service(Guid.NewGuid(), old, "Hidden", 1m, null, true, "owner", null, Now, Now),
                new Service(Guid.NewGuid(), null, "Consultation", 500m, null, true, "owner", null, Now, Now),
                new Service(Guid.NewGuid(), skin, "Facial", 2000m, null, true, "owner", null, Now, Now));
            context.Products.AddRange(
                new Product(Guid.NewGuid(), "8901", "Shampoo", "Retail", 800m, true, 0m, true, Now, Now),
                new Product(Guid.NewGuid(), null, "Gone", null, 1m, false, 0m, false, Now, Now));
            var bridal = new Package(Guid.NewGuid(), "Bridal Basic", null, 6000m, true, "owner", null, Now, Now);
            context.Packages.AddRange(bridal, new Package(Guid.NewGuid(), "Old Deal", null, 1m, false, "owner", null, Now, Now));
            context.PackageItems.Add(new DataPackageItem(bridal.Id, haircut, 1m));
            context.SaveChanges();
        }
        var vm = new CatalogueViewModel(new LocalCheckoutCatalogue(db));
        Assert.Equal(ViewStatus.Loading, vm.Status);
        await vm.LoadAsync();
        Assert.Equal(ViewStatus.Content, vm.Status);
        Assert.Equal(["Hair", "Skin", "Uncategorized"], vm.Categories.Select(category => category.Name));
        Assert.Equal(["<script>alert(1)</script>", "Haircut"], vm.Categories[0].Services.Select(service => service.Name));
        Assert.Equal("&lt;script&gt;alert(1)&lt;/script&gt;", vm.Categories[0].Services[0].NameHtml);
        Assert.Equal("Consultation", Assert.Single(vm.Categories[2].Services).Name);
        Assert.Equal("Shampoo", Assert.Single(vm.Products).Name);
        Assert.Equal(800m, vm.Products[0].SalePrice);
        Assert.Equal("Bridal Basic", Assert.Single(vm.Packages).Name);
        vm.SetSearch("  hair  ");
        Assert.Equal("hair", vm.Search);
        Assert.Equal("Haircut", Assert.Single(Assert.Single(vm.Categories).Services).Name);
        Assert.Empty(vm.Products);
        vm.SetSearch("zzz");
        Assert.Equal(ViewStatus.Empty, vm.Status);
        vm.SetSearch(new string('x', 500));
        Assert.Equal(CatalogueViewModel.MaxSearchLength, vm.Search.Length);
        var empty = new CatalogueViewModel(new FakeCatalogue(_ => Task.FromResult(new CheckoutCatalogueData([], [], []))));
        Assert.Equal(ViewStatus.Loading, empty.Status);
        await empty.LoadAsync();
        Assert.Equal(ViewStatus.Empty, empty.Status);
        var error = new CatalogueViewModel(new FakeCatalogue(_ => throw new InvalidOperationException("secret detail")));
        await error.LoadAsync();
        Assert.Equal(ViewStatus.Error, error.Status);
        Assert.Equal("Catalogue is unavailable. Try again.", error.ErrorMessage);
        Assert.DoesNotContain("secret", error.ErrorMessage);
        error.MarkOffline();
        Assert.Equal(ViewStatus.Offline, error.Status);
    }
    [Fact(DisplayName = "BIL-01/UXX-01: cart add/remove/quantity/clear uses BillMath, MoneyFormatter, immutable snapshots")]
    public void BIL01_Cart_MathAndSnapshots()
    {
        Assert.Equal("12,34,567", MoneyFormatter.Format(1234567m)); Assert.Equal("12,34,567.50", MoneyFormatter.Format(1234567.5m));
        Assert.Equal("1,23,456", MoneyFormatter.Format(123456m)); Assert.Equal("1,234", MoneyFormatter.Format(1234m)); Assert.Equal("100", MoneyFormatter.Format(100m));
        Assert.Equal("0", MoneyFormatter.Format(0m)); Assert.Equal("-12,34,567", MoneyFormatter.Format(-1234567m));
        var cart = new CartViewModel();
        cart.AddService(Guid.NewGuid(), "Haircut", 100.05m);
        var first = cart.Snapshot;
        Assert.Equal("service", Assert.Single(first.Lines).ItemType);
        Assert.Equal(100.05m, first.Subtotal);
        cart.AddProduct(Guid.NewGuid(), "Shampoo", 800m);
        var productLine = cart.Snapshot.Lines[1];
        cart.ChangeQuantity(productLine.LineId, 2m);
        Assert.Equal(2, cart.Snapshot.Lines.Count);
        Assert.Equal(1700.05m, cart.Snapshot.Subtotal);
        Assert.Equal("1,700.05", cart.Snapshot.SubtotalDisplay);
        Assert.Equal("1,600", cart.Snapshot.Lines[1].LineTotalDisplay);
        Assert.Equal(100.05m, first.Subtotal);
        Assert.Single(first.Lines);
        Assert.Throws<BillValidationException>(() => cart.ChangeQuantity(productLine.LineId, 0m)); Assert.Throws<BillValidationException>(() => cart.ChangeQuantity(productLine.LineId, -1m));
        Assert.Throws<BillValidationException>(() => cart.ChangeQuantity(productLine.LineId, CartViewModel.MaxQuantity + 1m)); Assert.Throws<BillValidationException>(() => cart.ChangeQuantity(productLine.LineId, 1.001m));
        cart.Remove(productLine.LineId);
        Assert.Equal(100.05m, cart.Snapshot.Subtotal);
        Assert.Throws<BillValidationException>(() => cart.Remove(Guid.NewGuid()));
        cart.Clear();
        Assert.Empty(cart.Snapshot.Lines);
        Assert.Equal(0m, cart.Snapshot.Subtotal);
    }
    [Fact(DisplayName = "BIL-02: custom line strips control chars, bounds description/price, item_type custom")]
    public void BIL02_CustomLine_ValidationAndEscaping()
    {
        var cart = new CartViewModel();
        cart.AddCustom("  Bridal\u0000 trial  ", 500m);
        var line = Assert.Single(cart.Snapshot.Lines);
        Assert.Equal(("custom", "Bridal trial", 500m), (line.ItemType, line.Description, line.LineTotal));
        cart.AddCustom("<img src=x onerror=1>", 0.01m);
        Assert.Equal("&lt;img src=x onerror=1&gt;", cart.Snapshot.Lines[1].DescriptionHtml);
        cart.AddCustom(new string('x', CartViewModel.MaxDescriptionLength + 50), 1m);
        Assert.Equal(CartViewModel.MaxDescriptionLength, cart.Snapshot.Lines[2].Description.Length);
        Assert.Throws<BillValidationException>(() => cart.AddCustom("  ", 10m)); Assert.Throws<BillValidationException>(() => cart.AddCustom("\u0000\u0001", 10m));
        Assert.Throws<BillValidationException>(() => cart.AddCustom("x", 0m)); Assert.Throws<BillValidationException>(() => cart.AddCustom("x", -1m));
        Assert.Throws<BillValidationException>(() => cart.AddCustom("x", 1.234m)); Assert.Throws<BillValidationException>(() => cart.AddCustom("x", 10000000000m));
    }
    [Fact(DisplayName = "BIL-03/D5: package below list sum expands to qty-1 service lines with package_id")]
    public void BIL03_Package_BelowListSum()
    {
        var package = new CataloguePackage(Guid.NewGuid(), "Bridal Basic", 5000m, [
            new CataloguePackageItem(Guid.NewGuid(), "Haircut", 1m, 1500m),
            new CataloguePackageItem(Guid.NewGuid(), "Facial", 1m, 2000m),
            new CataloguePackageItem(Guid.NewGuid(), "Manicure", 1m, 3000m)]);
        var expected = PackageAllocator.Allocate(package.Name, package.Price,
            package.Items.Select(item => new CorePackageItem(item.ServiceName, item.Quantity, item.ListPrice)).ToList());
        var cart = new CartViewModel();
        cart.AddPackage(package);
        var lines = cart.Snapshot.Lines;
        Assert.Equal(3, lines.Count);
        Assert.All(lines, line => Assert.Equal(1m, line.Quantity)); Assert.All(lines, line => Assert.Equal(package.Id, line.PackageId));
        Assert.All(lines, line => Assert.Equal("service", line.ItemType)); Assert.All(lines, line => Assert.Equal(DiscountType.None, line.DiscountType));
        Assert.Equal("Haircut (Bridal Basic)", lines[0].Description);
        Assert.Equal(expected.Select(line => line.UnitPrice), lines.Select(line => line.UnitPrice));
        Assert.Equal(5000m, cart.Snapshot.Subtotal);
        Assert.Equal(package.Items[0].ServiceId, lines[0].ServiceId);
        var discounted = BillMath.ComputeLine(lines[0].Description, 1m, lines[0].UnitPrice, DiscountType.Percent, 10m);
        Assert.True(discounted.DiscountAmount > 0m);
    }
    [Fact(DisplayName = "BIL-03/D5: quantity-2 package item and rounding edges allocate exactly")]
    public void BIL03_Package_QuantityAndRoundingEdges()
    {
        var haircut = Guid.NewGuid();
        var combo = new CataloguePackage(Guid.NewGuid(), "Combo", 5000m, [
            new CataloguePackageItem(haircut, "Haircut", 2m, 1500m),
            new CataloguePackageItem(Guid.NewGuid(), "Facial", 1m, 1000m)]);
        var cart = new CartViewModel();
        cart.AddPackage(combo);
        Assert.Equal([1875m, 1875m, 1250m], cart.Snapshot.Lines.Select(line => line.UnitPrice));
        Assert.Equal([haircut, haircut, combo.Items[1].ServiceId], cart.Snapshot.Lines.Select(line => line.ServiceId));
        Assert.Equal(5000m, cart.Snapshot.Subtotal);
        var edge = new CataloguePackage(Guid.NewGuid(), "Edge", 10m, [
            new CataloguePackageItem(Guid.NewGuid(), "A", 1m, 3m),
            new CataloguePackageItem(Guid.NewGuid(), "B", 1m, 2m),
            new CataloguePackageItem(Guid.NewGuid(), "C", 1m, 1m)]);
        var edgeCart = new CartViewModel();
        edgeCart.AddPackage(edge);
        Assert.Equal([5.00m, 3.33m, 1.67m], edgeCart.Snapshot.Lines.Select(line => line.UnitPrice));
        Assert.Equal(10m, edgeCart.Snapshot.Subtotal);
    }
    [Fact(DisplayName = "BIL-16: product lines use sale_price; cart has no stock-movement or outbox concept")]
    public void BIL16_Product_NoStockMovements()
    {
        using var db = Open();
        var cart = new CartViewModel();
        cart.AddProduct(Guid.NewGuid(), "Shampoo", 800m);
        var line = Assert.Single(cart.Snapshot.Lines);
        Assert.Equal(("product", 800m), (line.ItemType, line.UnitPrice));
        Assert.DoesNotContain(typeof(CartSnapshot).GetProperties(), property => property.Name.Contains("Stock"));
        using var context = Context(db);
        Assert.Equal(0, context.StockMovements.Count());
        Assert.Equal(0, context.Outbox.Count());
        Assert.False(db.IsWriteTransactionOpen);
    }
    private LocalDatabase Open([System.Runtime.CompilerServices.CallerMemberName] string name = "") =>
        LocalDatabase.Open(Path.Combine(_dir, name + ".db"), Path.Combine(_dir, name + ".key"), new XorProtector());
    private static SalonDbContext Context(LocalDatabase db) => new(db.CreateContextOptions<SalonDbContext>());
    private sealed class FakeCatalogue(Func<CancellationToken, Task<CheckoutCatalogueData>> load) : ICheckoutCatalogue
    {
        public Task<CheckoutCatalogueData> LoadAsync(CancellationToken cancellationToken = default) => load(cancellationToken);
    }
    private sealed class XorProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(value => (byte)(value ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(value => (byte)(value ^ 0xa5)).ToArray();
    }
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
}
