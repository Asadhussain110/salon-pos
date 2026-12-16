using System.Globalization;
using System.Net;
using System.Text;
using Salon.Core;
using Salon.Data;

namespace Salon.Services.Checkout;

public static class ReceiptRenderer
{
    private static readonly TimeZoneInfo Karachi = TimeZoneInfo.FindSystemTimeZoneById("Asia/Karachi");

    public static IReadOnlyList<string> Render(Bill bill, IReadOnlyList<BillItem> items,
        IReadOnlyList<BillPayment> payments, SalonSettings? settings, string salon)
    {
        var lines = new List<string>();
        AddBlock(lines, string.IsNullOrWhiteSpace(settings?.ReceiptHeader) ? salon : settings.ReceiptHeader);
        lines.Add("Bill " + Clean(bill.BillNo));
        if (bill.Status == "void")
            lines.Add(bill.VoidedAt is { } at
                ? "VOID " + TimeZoneInfo.ConvertTime(at, Karachi).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)
                : "VOID (date unavailable)");
        lines.Add(TimeZoneInfo.ConvertTime(bill.CreatedAt, Karachi).ToString("dd/MM/yyyy hh:mm tt", CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(bill.CustomerName)) lines.Add(Clean(bill.CustomerName));
        foreach (var item in items)
        {
            lines.Add(item.Quantity.ToString("0.##", CultureInfo.InvariantCulture) + " x " + Clean(item.Description));
            lines.Add($"{Pkr(item.UnitPrice)} each = {Pkr(item.LineTotal)}");
            if (item.DiscountAmount != 0) lines.Add($"Line discount: {Pkr(item.DiscountAmount)}");
        }
        lines.Add($"Subtotal: {Pkr(bill.Subtotal)}");
        lines.Add($"Bill discount: {Pkr(bill.DiscountAmount)}");
        lines.Add($"Tax: {Pkr(bill.TaxAmount)}");
        lines.Add($"Total: {Pkr(bill.Total)}");
        foreach (var payment in payments) lines.Add($"{Clean(payment.Method)}: {Pkr(payment.Amount)}");
        var credit = payments.Where(payment => payment.Method == "credit").Sum(payment => payment.Amount);
        if (credit > 0) lines.Add($"Credit on this bill: {Pkr(credit)}");
        AddBlock(lines, settings?.ReceiptFooter);
        return lines;
    }

    public static string Html(IEnumerable<string> lines) =>
        "<pre>" + WebUtility.HtmlEncode(string.Join('\n', lines)) + "</pre>";

    private static string Pkr(decimal amount) => "PKR " + MoneyFormatter.Format(amount);
    private static string Clean(string text) => new(text.Where(character => !char.IsControl(character)).ToArray());
    private static void AddBlock(List<string> lines, string? text)
    {
        if (text is not null) lines.AddRange(text.ReplaceLineEndings("\n").Split('\n').Select(Clean));
    }
}

public interface IReceiptPrinter
{
    void Print(IReadOnlyList<string> lines);
}

public interface IDrawer
{
    void Open();
}

public interface IRawPrinter
{
    void Write(byte[] data);
}

public sealed class ThermalPrinter(IRawPrinter printer, int width) : IReceiptPrinter
{
    public void Print(IReadOnlyList<string> lines) => printer.Write(EscPos.Receipt(lines, width));
}

public sealed class EscPosDrawer(IRawPrinter printer) : IDrawer
{
    public void Open() => printer.Write([0x1b, 0x70, 0, 25, 250]);
}

public static class EscPos
{
    public static byte[] Receipt(IEnumerable<string> lines, int width)
    {
        var columns = width switch
        {
            58 => 32,
            80 => 48,
            _ => throw new ArgumentOutOfRangeException(nameof(width), "Unsupported receipt width."),
        };
        using var output = new MemoryStream();
        output.Write([0x1b, 0x40]);
        foreach (var line in lines)
        {
            var column = 0;
            foreach (var rune in line.EnumerateRunes())
            {
                if (column == columns)
                {
                    output.WriteByte(10);
                    column = 0;
                }
                // Printable ASCII is shared by ESC/POS code pages. Never emit data as commands.
                output.WriteByte(rune.Value is >= 32 and <= 126 ? (byte)rune.Value : (byte)'?');
                column++;
            }
            output.WriteByte(10);
        }
        output.Write([10, 10, 0x1d, 0x56, 0]);
        return output.ToArray();
    }
}
