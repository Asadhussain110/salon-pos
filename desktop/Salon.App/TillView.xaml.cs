using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Salon.ViewModels;

namespace Salon.App;

public partial class TillView : UserControl
{
    public TillView()
    {
        InitializeComponent();
        DataContextChanged += async (_, e) =>
        {
            if (IsLoaded && IsVisible && e.NewValue is TillScreenViewModel model) await model.ReloadAsync(model.Online);
        };
    }
    private TillScreenViewModel? Model => DataContext as TillScreenViewModel;

    private async void Enter(object sender, RoutedEventArgs e)
    {
        if (Model is { } model) await model.ReloadAsync(model.Online);
    }

    private async void Online(object sender, RoutedEventArgs e)
    {
        if (Model is { } model) await model.ReloadAsync(true);
    }

    private async void Offline(object sender, RoutedEventArgs e)
    {
        if (Model is { } model) await model.ReloadAsync(false);
    }

    private async void SelectSession(object sender, SelectionChangedEventArgs e)
    {
        if (Model is { Ready: true } model && sender is ListBox { SelectedItem: TillHistory row } && row != model.Selected)
            await model.SelectAsync(row);
    }

    private async void Begin(object sender, RoutedEventArgs e)
    {
        if (Model is not { } model || sender is not Button { Tag: TillAction action }) return;
        await model.BeginAsync(action);
        if (model.Editing) { TillAmount.Focus(); TillAmount.SelectAll(); }
        if (model.Confirming) Back.Focus();
    }

    private void Review(object sender, RoutedEventArgs e)
    {
        Model?.Review();
        if (Model?.Confirming == true) Back.Focus();
    }

    private async void Confirm(object sender, RoutedEventArgs e)
    {
        if (Model is { } model) await model.ConfirmAsync();
    }

    private void Cancel(object sender, RoutedEventArgs e) => Model?.Cancel();
    private void Shortcut(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Model is not { Ready: true, Browsing: false } model) return;
        model.Cancel(); e.Handled = true;
    }
}
