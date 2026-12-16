using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
namespace Salon.Services.Checkout;
public static class CustomerRules
{
    /// <summary>BIL-07: a walk-in (no customer) is allowed only without credit or sharing.</summary>
    public static bool IsWalkInAllowed(bool hasCreditLine, bool isSharing) =>
        CheckoutRules.IsWalkInAllowed(hasCreditLine, isSharing);
}
public sealed class CustomerWriteException(bool inactive = false)
    : InvalidOperationException(inactive
        ? "Customer is inactive. Use the existing record or ask the owner to reactivate."
        : "Customer could not be saved on this PC.");
public sealed record CustomerSummary(Guid Id, string Phone, string FullName, bool CreditAllowed, decimal? CreditLimit, bool IsActive)
{
    public string FullNameHtml => WebUtility.HtmlEncode(FullName);
    public override string ToString() =>
        $"CustomerSummary {{ Id = {Id}, CreditAllowed = {CreditAllowed}, IsActive = {IsActive} }}";
}
/// <summary>BIL-07/D8: local-mirror customer lookup and create; no network or sync path.</summary>
public sealed class LocalCustomerDirectory(LocalDatabase database, TimeProvider? clock = null)
{
    public const int MaxQueryLength = 100;
    public const int MaxNameLength = 120;
    public const int MaxResults = 50;
    public IReadOnlyList<CustomerSummary> Search(string? query, int maxResults = 20)
    {
        var text = Clean(query, MaxQueryLength);
        if (text.Length == 0 || maxResults <= 0) return [];
        var limit = Math.Min(maxResults, MaxResults);
        var phoneText = text.All(character => char.IsAsciiDigit(character) || character is ' ' or '-' or '+');
        var digits = phoneText ? new string(text.Where(char.IsAsciiDigit).ToArray()) : "";
        var canonical = TryCanonicalPhone(text);
        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        return context.Customers.AsNoTracking().Where(row => row.IsActive).ToList()
            .Where(row => (canonical is not null && row.Phone == canonical)
                || (canonical is null && digits.Length >= 3 && row.Phone.Contains(digits, StringComparison.Ordinal))
                || row.FullName.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(row => canonical is not null && row.Phone == canonical)
            .ThenBy(row => row.FullName, StringComparer.Ordinal)
            .ThenBy(row => row.Phone, StringComparer.Ordinal)
            .ThenBy(row => row.Id)
            .Take(limit)
            .Select(ToSummary)
            .ToList();
    }
    public CustomerSummary CreateOrGet(string? fullName, string? phone, Guid actorStaffId, Guid? deviceId = null)
    {
        var name = Clean(fullName, MaxNameLength);
        if (name.Length == 0) throw new BillValidationException("Customer name is required");
        PhoneNumber parsed;
        try { parsed = Normalization.Phone(phone); }
        catch (NormalizationException ex) { throw new BillValidationException(ex.Message); }
        if (actorStaffId == Guid.Empty) throw new CustomerWriteException();
        using var session = LocalWriteSession.Begin(database, actorStaffId);
        DeviceIdentity identity;
        try { identity = DeviceIdentityStore.GetRequired(session.Context); }
        catch (DeviceIdentityException) { throw new CustomerWriteException(); }
        if ((deviceId.HasValue && deviceId != identity.DeviceId) ||
            !session.Context.StaffFor(identity.BranchId).Any(s => s.Id == actorStaffId))
            throw new CustomerWriteException();
        var existing = session.Context.Customers.AsNoTracking()
            .FirstOrDefault(row => row.Phone == parsed.Digits);
        if (existing is { IsActive: false }) throw new CustomerWriteException(inactive: true);
        if (existing is not null) return ToSummary(existing);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var customer = new Customer(UuidV7.NewGuid(), parsed.Digits, name, null, null, null,
            true, null, true, identity.DeviceId, actorStaffId, now, now);
        session.Add(customer, "customers", "insert", customer.Id);
        try { session.Commit(); }
        catch (Exception error) when (error is DbUpdateException or SqliteException)
        {
            throw new CustomerWriteException();
        }
        return ToSummary(customer);
    }
    private static string? TryCanonicalPhone(string text)
    {
        try { return Normalization.Phone(text).Digits; }
        catch (NormalizationException) { return null; }
    }
    private static CustomerSummary ToSummary(Customer row) =>
        new(row.Id, row.Phone, row.FullName, row.CreditAllowed, row.CreditLimit, row.IsActive);
    private static string Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var text = new string(value.Where(character => !char.IsControl(character)).ToArray());
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length > max ? text[..max] : text;
    }
}
