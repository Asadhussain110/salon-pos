using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Salon.ViewModels;

namespace Salon.App;

public partial class CheckoutView : UserControl
{
    public CheckoutView() => InitializeComponent();
    private CheckoutScreenViewModel? Model => DataContext as CheckoutScreenViewModel;

    private void BindCheckout(object sender, DependencyPropertyChangedEventArgs e)
    {
        CheckoutTabs.SelectedIndex = 0;
        if (e.OldValue is CheckoutScreenViewModel old)
        {
            old.FocusRequested -= FocusInput;
            old.CancelRequested -= AskDiscard;
        }
        if (e.NewValue is CheckoutScreenViewModel next)
        {
            next.FocusRequested += FocusInput;
            next.CancelRequested += AskDiscard;
        }
    }

    private void TillVisibility(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TabItem { IsSelected: true, Visibility: Visibility.Collapsed }) CheckoutTabs.SelectedIndex = 0;
    }

    private void FocusInput(CheckoutTarget target) => (target switch
    {
        CheckoutTarget.Search => (Control)Search,
        CheckoutTarget.Customer => Customer,
        CheckoutTarget.Payment => Payment,
        CheckoutTarget.Discount => Discount,
        _ => Barcode,
    }).Focus();

    private void Shortcut(object sender, KeyEventArgs e) =>
        e.Handled = CheckoutTabs.SelectedIndex == 0 && Model?.Shortcuts.TryExecute(e.Key.ToString()) == true;

    private void Scan(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (Model is { } model && model.Barcode(Barcode.Text) is { } form)
            new CreateProductDialog(form, model.SaveProduct) { Owner = Window.GetWindow(this) }.ShowDialog();
        Barcode.Clear();
        Barcode.Focus();
    }
    private void CategoryChanged(object sender, SelectionChangedEventArgs e) => Model?.PickCategory.Execute(null);
    private void AllCategories(object sender, RoutedEventArgs e) => Categories.SelectedIndex = -1;
    private void AddItem(object sender, MouseButtonEventArgs e) => Model?.Add.Execute(null);
    private void Discard(object sender, RoutedEventArgs e) => AskDiscard();

    private async void AskDiscard()
    {
        if (Model is { HasOpenBill: true } model && MessageBox.Show(Window.GetWindow(this), "Discard this unsaved bill?",
            "Discard cart", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            await model.DiscardAsync();
    }
}
