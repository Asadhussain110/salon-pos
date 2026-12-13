using System.Net;
using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
namespace Salon.Services.Checkout;
public sealed record CatalogueService(Guid Id, string Name, decimal Price) { public string NameHtml => WebUtility.HtmlEncode(Name); }
public sealed record CatalogueCategory(Guid? Id, string Name, IReadOnlyList<CatalogueService> Services) { public string NameHtml => WebUtility.HtmlEncode(Name); }
public sealed record CatalogueProduct(Guid Id, string Name, string? Barcode, decimal SalePrice) { public string NameHtml => WebUtility.HtmlEncode(Name); }
public sealed record CataloguePackageItem(Guid ServiceId, string ServiceName, decimal Quantity, decimal ListPrice);
public sealed record CataloguePackage(Guid Id, string Name, decimal Price, IReadOnlyList<CataloguePackageItem> Items) { public string NameHtml => WebUtility.HtmlEncode(Name); }
public sealed record CheckoutCatalogueData(IReadOnlyList<CatalogueCategory> Categories,
    IReadOnlyList<CatalogueProduct> Products, IReadOnlyList<CataloguePackage> Packages);
public interface ICheckoutCatalogue
{
    Task<CheckoutCatalogueData> LoadAsync(CancellationToken cancellationToken = default);
}
public sealed class LocalCheckoutCatalogue(LocalDatabase database) : ICheckoutCatalogue
{
    public Task<CheckoutCatalogueData> LoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        var categories = context.ServiceCategories.AsNoTracking().Where(row => row.IsActive).ToList();
        var services = context.Services.AsNoTracking().Where(row => row.IsActive).ToList();
        var grouped = categories.OrderBy(row => row.SortOrder).ThenBy(row => row.Name, StringComparer.Ordinal)
            .Select(row => new CatalogueCategory(row.Id, row.Name, services
                .Where(service => service.CategoryId == row.Id)
                .OrderBy(service => service.Name, StringComparer.Ordinal)
                .Select(service => new CatalogueService(service.Id, service.Name, service.Price)).ToList()))
            .Where(category => category.Services.Count > 0).ToList();
        var uncategorized = services.Where(service => service.CategoryId is null)
            .OrderBy(service => service.Name, StringComparer.Ordinal)
            .Select(service => new CatalogueService(service.Id, service.Name, service.Price)).ToList();
        if (uncategorized.Count > 0) grouped.Add(new CatalogueCategory(null, "Uncategorized", uncategorized));
        var products = context.Products.AsNoTracking().Where(row => row.IsActive).ToList()
            .OrderBy(row => row.Name, StringComparer.Ordinal)
            .Select(row => new CatalogueProduct(row.Id, row.Name, row.Barcode, row.SalePrice)).ToList();
        var packageRows = context.Packages.AsNoTracking().Where(row => row.IsActive).ToList()
            .OrderBy(row => row.Name, StringComparer.Ordinal).ToList();
        var packageIds = packageRows.Select(row => row.Id).ToHashSet();
        var packageItems = (from item in context.PackageItems.AsNoTracking()
                            join service in context.Services.AsNoTracking() on item.ServiceId equals service.Id
                            where packageIds.Contains(item.PackageId)
                            select new { item.PackageId, item.ServiceId, service.Name, service.Price, item.Quantity }).ToList();
        var packages = packageRows.Select(row => new CataloguePackage(row.Id, row.Name, row.Price,
                packageItems.Where(item => item.PackageId == row.Id)
                    .OrderBy(item => item.Name, StringComparer.Ordinal)
                    .Select(item => new CataloguePackageItem(item.ServiceId, item.Name, item.Quantity, item.Price)).ToList()))
            .Where(package => package.Items.Count > 0).ToList();
        return Task.FromResult(new CheckoutCatalogueData(grouped, products, packages));
    }
}
