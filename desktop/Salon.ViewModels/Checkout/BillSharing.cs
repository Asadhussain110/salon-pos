using System.Net.Mail;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;

namespace Salon.ViewModels;

public enum BillShareChannel { WhatsApp, Email }

public interface IBillLinkLauncher
{
    void Open(string uri);
}

public sealed partial class ReceiptActions
{
    private const string DefaultTemplate = "Thank you for visiting {salon}! Bill {bill_no}: {services}. Total: PKR {total}.";

    public void Share(Guid billId, Guid actor, BillShareChannel channel, IBillLinkLauncher launcher)
    {
        var name = channel switch
        {
            BillShareChannel.WhatsApp => "whatsapp",
            BillShareChannel.Email => "email",
            _ => throw new CheckoutSaveException("Unsupported bill sharing channel."),
        };
        var link = Record(billId, actor, name, (db, bill, items, settings, salon) =>
        {
            if (bill.Status == "void") throw new CheckoutSaveException("Voided bills cannot be shared.");
            if (bill.CustomerId is not Guid id) throw new CheckoutSaveException(CheckoutBlockers.CustomerRequired);
            var customer = db.Customers.AsNoTracking().SingleOrDefault(row => row.Id == id && row.IsActive)
                ?? throw new CheckoutSaveException("The selected customer is unavailable.");
            var text = TemplateTokens().Replace(settings?.WhatsappTemplate ?? DefaultTemplate, token => token.Value switch
            {
                "{salon}" => salon,
                "{bill_no}" => bill.BillNo,
                "{services}" => string.Join(", ", items.Where(item => item.ItemType == "service").Select(item => item.Description)),
                _ => MoneyFormatter.Format(bill.Total),
            });
            if (channel == BillShareChannel.Email) return Email(customer.Email, bill.BillNo, text, settings);
            try { return Normalization.WhatsAppUrl(customer.Phone, text); }
            catch (NormalizationException) { throw new CheckoutSaveException("A valid customer phone is required."); }
        });
        try { launcher.Open(link); }
        catch (Exception) { throw new CheckoutSaveException("The bill sharing app could not be opened."); }
    }

    private static string Email(string? email, string billNo, string text, SalonSettings? settings)
    {
        if (settings?.EmailEnabled == false) throw new CheckoutSaveException("Email sharing is disabled.");
        if (email is null || email.Any(char.IsControl) || !MailAddress.TryCreate(email, out var address) ||
            !string.Equals(email, address.Address, StringComparison.Ordinal))
            throw new CheckoutSaveException("A valid customer email is required.");
        var recipient = Uri.EscapeDataString(address.Address).Replace("%40", "@", StringComparison.Ordinal);
        return $"mailto:{recipient}?subject={Uri.EscapeDataString("Bill " + billNo)}&body={Uri.EscapeDataString(text)}";
    }

    [GeneratedRegex(@"\{(?:salon|bill_no|services|total)\}")]
    private static partial Regex TemplateTokens();
}
