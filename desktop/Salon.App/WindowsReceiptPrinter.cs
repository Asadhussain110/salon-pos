using System.Printing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Salon.Services.Checkout;

namespace Salon.App;

public sealed class WindowsReceiptPrinter(string queueName) : IReceiptPrinter
{
    public void Print(IReadOnlyList<string> lines)
    {
        using var server = new LocalPrintServer();
        using var queue = server.GetPrintQueue(queueName);
        var dialog = new PrintDialog { PrintQueue = queue };
        var document = new FlowDocument
        {
            PageWidth = dialog.PrintableAreaWidth,
            PageHeight = dialog.PrintableAreaHeight,
            PagePadding = new Thickness(24),
            ColumnWidth = double.PositiveInfinity,
        };
        foreach (var line in lines) document.Blocks.Add(new Paragraph(new Run(line)) { Margin = new Thickness(0) });
        dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, "Salon receipt");
    }
}

public sealed class WindowsRawPrinter(string queueName) : IRawPrinter
{
    public void Write(byte[] data)
    {
        if (!OpenPrinter(queueName, out var handle, IntPtr.Zero)) throw Failed();
        try
        {
            var document = new DocumentInfo("Salon receipt device", null, "RAW");
            if (StartDocPrinter(handle, 1, document) == 0) throw Failed();
            try
            {
                if (!StartPagePrinter(handle) || !WritePrinter(handle, data, data.Length, out var length) ||
                    length != data.Length || !EndPagePrinter(handle) || !EndDocPrinter(handle))
                    throw Failed();
            }
            catch
            {
                AbortPrinter(handle);
                throw;
            }
        }
        finally { ClosePrinter(handle); }
    }

    private static InvalidOperationException Failed() => new("Printer queue could not accept the job.");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private sealed class DocumentInfo(string name, string? output, string type)
    {
        public string Name = name;
        public string? Output = output;
        public string Type = type;
    }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode)]
    private static extern bool OpenPrinter(string name, out IntPtr handle, IntPtr defaults);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode)]
    private static extern int StartDocPrinter(IntPtr handle, int level, [In] DocumentInfo info);
    [DllImport("winspool.drv")]
    private static extern bool StartPagePrinter(IntPtr handle);
    [DllImport("winspool.drv")]
    private static extern bool WritePrinter(IntPtr handle, byte[] bytes, int count, out int written);
    [DllImport("winspool.drv")]
    private static extern bool EndPagePrinter(IntPtr handle);
    [DllImport("winspool.drv")]
    private static extern bool EndDocPrinter(IntPtr handle);
    [DllImport("winspool.drv")]
    private static extern bool AbortPrinter(IntPtr handle);
    [DllImport("winspool.drv")]
    private static extern bool ClosePrinter(IntPtr handle);
}
