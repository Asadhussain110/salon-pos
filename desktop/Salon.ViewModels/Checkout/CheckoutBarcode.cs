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

    public BarcodeResult Submit(CartViewModel cart, Guid actor, string? input)
    {
        if (!Enabled) return BarcodeResult.Disabled;
        var code = input?.Trim();
        if (code is null || code.Length is 0 or > MaxLength || code.Any(char.IsControl))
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
                cart.AddProduct(product.Id, product.Name, product.SalePrice);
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
