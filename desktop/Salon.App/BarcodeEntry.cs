using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using Salon.ViewModels;

namespace Salon.App;

public sealed class BarcodeEntry : StackPanel
{
    private readonly TextBox _input = new() { MaxLength = CheckoutBarcode.MaxLength + 1 };
    private readonly Button _create = new() { Content = "Create product", Visibility = Visibility.Collapsed };
    private readonly TextBlock _status = new();

    public BarcodeEntry(CheckoutBarcode barcode, CartViewModel cart, Func<Guid> actor)
    {
        AutomationProperties.SetName(_input, "Barcode");
        Children.Add(_input);
        Children.Add(_status);
        Children.Add(_create);
        RefreshFeature(barcode);
        _input.TextChanged += (_, _) => { _create.Visibility = Visibility.Collapsed; _status.Text = ""; };
        _input.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            var result = barcode.Submit(cart, actor(), _input.Text);
            if (result == BarcodeResult.Added) _input.Clear();
            _create.Visibility = result == BarcodeResult.OfferCreate ? Visibility.Visible : Visibility.Collapsed;
            _status.Text = result switch
            {
                BarcodeResult.Invalid => "Enter a valid barcode.",
                BarcodeResult.Unknown or BarcodeResult.OfferCreate => "Product not found.",
                BarcodeResult.Unavailable => "Barcode lookup is unavailable.",
                _ => "",
            };
            RefreshFeature(barcode);
        };
        _create.Click += (_, _) =>
        {
            // Recheck current actor and gate before offering the product form.
            if (barcode.Submit(cart, actor(), _input.Text) == BarcodeResult.OfferCreate)
                CreateProductRequested?.Invoke(_input.Text.Trim());
            _create.Visibility = Visibility.Collapsed;
        };
    }

    public event Action<string>? CreateProductRequested;
    public void RefreshFeature(CheckoutBarcode barcode) =>
        Visibility = barcode.Enabled ? Visibility.Visible : Visibility.Collapsed;
}
