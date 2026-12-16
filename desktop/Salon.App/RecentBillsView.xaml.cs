using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Salon.ViewModels;

namespace Salon.App;

public partial class RecentBillsView : UserControl
{
    public RecentBillsView() => InitializeComponent();
    private RecentBillsViewModel? Model => DataContext as RecentBillsViewModel;

    private async void Confirm(object sender, RoutedEventArgs e)
    {
        if (Model is { } model) await model.ConfirmAsync(MainWindow.Take(Pin));
    }

    private void CancelShortcut(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Model is not { IsConfirming: true } model) return;
        model.Cancel.Execute(null);
        e.Handled = true;
    }

    private void ApprovalVisibility(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (Pin is null) return;
        if (!Approval.IsVisible) Pin.Clear();
        else Dispatcher.BeginInvoke(new Action(() => (Reason.IsVisible ? (Control)Reason : Manager).Focus()));
    }
}
