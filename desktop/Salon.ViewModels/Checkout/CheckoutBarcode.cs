using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;

namespace Salon.ViewModels;

public enum BarcodeResult { Disabled, Invalid, Added, Unknown, OfferCreate, Unavailable }

public sealed class CheckoutBarcode(LocalDatabase database, Func<bool> enabled)
{
    public const int MaxLength = 128;
    public bool Enabled => enabled();

    public (CreateProductViewModel? Create, string? Message) Scan(CartViewModel cart, Guid actor,
        string input, Func<bool> writable, TimeProvider? clock = null) => Submit(cart, actor, input) switch
    {
        BarcodeResult.OfferCreate when writable() =>
            (new(database, cart, actor, input, () => Enabled && writable(), clock ?? TimeProvider.System), null),
        BarcodeResult.OfferCreate => (null, "Product creation is unavailable."),
        BarcodeResult.Unknown => (null, "Product not found, ask a manager"),
        BarcodeResult.Invalid => (null, "Enter a valid barcode."),
        BarcodeResult.Unavailable => (null, "Barcode lookup is unavailable."),
        _ => (null, null),
    };

    internal static bool IsValidCode(string? code) =>
        code is { Length: > 0 and <= MaxLength } && !code.Any(char.IsControl);

    public void RefreshProductIds(CartViewModel cart)
    {
        if (!cart.Snapshot.Lines.Any(line => line.ProductBarcode is not null)) return;
        database.ReadForWrite(() =>
        {
            using var db = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
            cart.RebindProductIds(line => ResolveProductId(db, line));
            return true;
        });
    }

    internal static Guid? ResolveProductId(SalonDbContext db, CartLine line)
    {
        if (line.ProductBarcode is null || db.Products.Any(product => product.Id == line.ProductId))
            return line.ProductId;
        return db.Products.Where(product => product.Barcode == line.ProductBarcode && product.IsActive)
            .Select(product => (Guid?)product.Id).SingleOrDefault()
            ?? throw new CheckoutSaveException("The selected product is unavailable.");
    }

    public BarcodeResult Submit(CartViewModel cart, Guid actor, string? input)
    {
        if (!Enabled) return BarcodeResult.Disabled;
        var code = input?.Trim();
        if (!IsValidCode(code))
            return BarcodeResult.Invalid;
        try
        {
            return database.ReadForWrite(() =>
            {
                using var db = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
                var role = CheckoutActor.Require(db, actor, DeviceIdentityStore.GetRequired(db).BranchId);
                var product = db.Products.AsNoTracking().SingleOrDefault(row => row.Barcode == code);
                if (product is null)
                    return role is "manager" or "owner" ? BarcodeResult.OfferCreate : BarcodeResult.Unknown;
                if (!product.IsActive) return BarcodeResult.Unknown;
                cart.AddProduct(product.Id, product.Name, product.SalePrice, code);
                return BarcodeResult.Added;
            });
        }
        catch (Exception error) when (error is CheckoutSaveException or DeviceIdentityException or
            SqliteException or LocalWriteBusyException or BillValidationException)
        {
            return BarcodeResult.Unavailable;
        }
    }
}
