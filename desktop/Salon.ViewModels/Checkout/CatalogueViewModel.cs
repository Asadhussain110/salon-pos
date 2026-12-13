using Salon.Core;
using Salon.Services.Checkout;
namespace Salon.ViewModels;
public sealed class CatalogueViewModel(ICheckoutCatalogue catalogue)
{
    public const int MaxSearchLength = 100;
    private CheckoutCatalogueData _data = new([], [], []);
    public ViewStatus Status { get; private set; } = ViewStatus.Loading;
    public string Search { get; private set; } = "";
    public IReadOnlyList<CatalogueCategory> Categories { get; private set; } = [];
    public IReadOnlyList<CatalogueProduct> Products { get; private set; } = [];
    public IReadOnlyList<CataloguePackage> Packages { get; private set; } = [];
    public string? ErrorMessage { get; private set; }
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        Status = ViewStatus.Loading;
        ErrorMessage = null;
        try { _data = await catalogue.LoadAsync(cancellationToken); Apply(); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { Status = ViewStatus.Error; ErrorMessage = "Catalogue is unavailable. Try again."; }
    }
    public void SetSearch(string? search)
    {
        var value = (search ?? "").Trim();
        if (value.Length > MaxSearchLength) value = value[..MaxSearchLength];
        Search = value;
        if (Status is ViewStatus.Content or ViewStatus.Empty) Apply();
    }
    public void MarkOffline() => Status = ViewStatus.Offline;
    private void Apply()
    {
        bool Match(string name) => Search.Length == 0 || name.Contains(Search, StringComparison.OrdinalIgnoreCase);
        var categories = _data.Categories
            .Select(category => new CatalogueCategory(category.Id, category.Name,
                category.Services.Where(service => Match(service.Name)).ToList()))
            .Where(category => category.Services.Count > 0).ToList();
        Categories = categories;
        Products = _data.Products.Where(product => Match(product.Name)).ToList();
        Packages = _data.Packages.Where(package => Match(package.Name)).ToList();
        Status = categories.Count == 0 && Products.Count == 0 && Packages.Count == 0 ? ViewStatus.Empty : ViewStatus.Content;
    }
}
