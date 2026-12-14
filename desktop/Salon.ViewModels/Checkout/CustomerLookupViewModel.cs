using Salon.Services.Checkout;
namespace Salon.ViewModels;
/// <summary>BIL-07 platform-neutral customer autocomplete/create selection for the cart.</summary>
public sealed class CustomerLookupViewModel(
    LocalCustomerDirectory directory,
    CartViewModel cart,
    Guid actorStaffId,
    Guid? deviceId = null)
{
    public IReadOnlyList<CustomerSummary> Results { get; private set; } = [];
    public CustomerSummary? Selected { get; private set; } public Guid? CustomerId => Selected?.Id;
    public void Search(string? query, int maxResults = 20) =>
        Results = directory.Search(query, maxResults);
    public void Select(Guid customerId)
    {
        Selected = Results.FirstOrDefault(row => row.Id == customerId)
            ?? throw new InvalidOperationException("Select a customer from the current search results.");
        cart.SetCustomer(Selected.Id);
    }
    public CustomerSummary CreateOrGet(string? fullName, string? phone)
    {
        var customer = directory.CreateOrGet(fullName, phone, actorStaffId, deviceId);
        Selected = customer;
        Results = [customer];
        cart.SetCustomer(customer.Id);
        return customer;
    }
    /// <summary>Re-reads the selected phone after sync; an id-remap rebinds the cart to the survivor.</summary>
    public void RefreshSelection()
    {
        if (Selected is null) { cart.SetCustomer(null); return; }
        var phone = Selected.Phone;
        Selected = directory.Search(phone).FirstOrDefault(row => row.Phone == phone);
        cart.SetCustomer(Selected?.Id);
    }
}
