using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Salon.ViewModels;

namespace Salon.App;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(5) };

    public MainWindow()
    {
        InitializeComponent();
        _refresh.Tick += async (_, _) => await Model.RefreshAsync();
        Closed += (_, _) => _refresh.Stop();
    }

    private ShellViewModel Model => (ShellViewModel)DataContext;
    public async Task BindAsync(ShellViewModel model)
    {
        DataContext = model;
        await model.RefreshAsync();
        Startup.Visibility = Visibility.Collapsed;
        _refresh.Start();
    }

    public void ShowStartupFailure() => Startup.Text = "Salon POS could not start. Close the window and try again.";
    private async void Activate(object sender, RoutedEventArgs e) => await Model.ActivateAsync(Take(Code));
    private async void PinLogin(object sender, RoutedEventArgs e) => await Model.AuthenticateAsync(Take(Pin), false);
    private async void PasswordLogin(object sender, RoutedEventArgs e) => await Model.AuthenticateAsync(Take(Password), true);
    private async void SetupLogin(object sender, RoutedEventArgs e) => await Model.SignInForSetupAsync(Take(SetupPassword));
    private async void SelectSetupBranch(object sender, SelectionChangedEventArgs e)
    {
        if (SetupBranch.SelectedValue is Guid branch && DataContext is ShellViewModel model)
            await model.SelectSetupBranchAsync(branch);
    }

    internal static string Take(PasswordBox input)
    {
        var value = input.Password;
        input.Clear();
        return value;
    }
}
