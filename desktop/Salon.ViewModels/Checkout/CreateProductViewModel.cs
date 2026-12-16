using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;

namespace Salon.ViewModels;

public sealed class CreateProductViewModel(LocalDatabase database, CartViewModel cart, Guid actor,
    string barcode, Func<bool> canWrite, TimeProvider clock) : WindowViewModel
{
    public const int MaxNameLength = CartViewModel.MaxDescriptionLength;
    public string Name { get; set; } = "";
    public string Barcode { get; } = barcode.Trim();
    public string SalePrice { get; set; } = "";
    public string? Message { get; private set; }

    public bool TrySave()
    {
        Message = null;
        try
        {
            if (!canWrite()) return Fail("Product creation is unavailable.");
            var name = new string(Name.Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (name.Length is 0 or > MaxNameLength) return Fail("Enter a product name of up to 120 characters.");
            if (!CheckoutBarcode.IsValidCode(Barcode)) return Fail("Enter a valid barcode.");
            var priceText = SalePrice.Trim();
            var point = priceText.IndexOf('.');
            if ((point >= 0 && priceText.Length - point > 3) ||
                !decimal.TryParse(priceText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var price) ||
                price is <= 0m or > 9999999999.99m)
                return Fail("Enter a sale price above zero with at most two decimal places.");

            using var session = LocalWriteSession.Begin(database, actor);
            var db = session.Context;
            var role = CheckoutActor.Require(db, actor, DeviceIdentityStore.GetRequired(db).BranchId);
            if (role is not ("manager" or "owner")) return Fail("Product not found, ask a manager");
            var product = db.Products.AsNoTracking().SingleOrDefault(row => row.Barcode == Barcode);
            if (product is { IsActive: false }) return Fail("Product is inactive. Ask the owner to reactivate it.");
            if (product is null)
            {
                var now = clock.GetUtcNow();
                // Mirror the SQL defaults locally. The server owns timestamps and has no required cost row.
                product = new Product(UuidV7.NewGuid(), Barcode, name, null, price, true, 0m, true, now, now);
                db.Products.Add(product);
                session.Enqueue("products", "insert", product.Id, new { product.Id, product.Barcode, product.Name, product.SalePrice });
                session.Commit();
            }
            cart.AddProduct(product.Id, product.Name, product.SalePrice, Barcode);
            return true;
        }
        catch (Exception error) when (error is CheckoutSaveException or DeviceIdentityException or ArgumentException or
            DbUpdateException or SqliteException or LocalWriteBusyException or BillValidationException)
        {
            return Fail("Product could not be saved on this PC.");
        }
    }

    private bool Fail(string message)
    {
        Message = message;
        Update(nameof(Message));
        return false;
    }
}
