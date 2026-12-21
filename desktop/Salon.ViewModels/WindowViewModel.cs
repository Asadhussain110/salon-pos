using System.ComponentModel;
using System.Windows.Input;
using Salon.Services.Auth;

namespace Salon.ViewModels;

public abstract class WindowViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Update(string? property = null) => PropertyChanged?.Invoke(this, new(property));
    protected static ICommand Command(Action execute) => new CheckoutCommand(execute);
    protected static ICommand AsyncCommand(Func<Task> execute) => new CheckoutCommand(async () => await execute());
    internal static string Karachi(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value,
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Karachi")).ToString("dd/MM/yyyy hh:mm tt", System.Globalization.CultureInfo.InvariantCulture);
}

public sealed class ShellViewModel(AppComposition app, Func<StaffActor, CheckoutScreenViewModel> checkout) : WindowViewModel
{
    private bool _busy;
    private StaffActor? _actor;
    public ShellRoute Route => ShellRoute.Resolve(app.Activation is not null, app.Device is not null,
        _actor is not null, app.Licenses.Current);
    public string Title => app.Branding.DisplayNamePlain is { Length: > 0 } name ? name : "Salon POS";
    public IReadOnlyList<BannerItem> Banners => app.ReadBanners(_actor?.Role).Items;
    public string? NetworkStatus => System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()
        ? null : "Network disconnected. Local work will sync after reconnect.";
    public IReadOnlyList<StaffActor> Staff { get; private set; } = [];
    public StaffActor? SelectedStaff { get; set; }
    public string Email { get; set; } = "";
    public string DeviceName { get; set; } = Environment.MachineName;
    public string? Message { get; private set; }
    public bool Busy => _busy;
    public CheckoutScreenViewModel? Till { get; private set; }
    public FinishSetupViewModel? Setup { get; private set; }
    public bool NeedsSetupSignIn => Setup is null;
    public bool HasSetup => Setup is not null;
    public ICommand SubmitSetup => AsyncCommand(CompleteSetupAsync);
    public ICommand RestartSetup => Command(() =>
    {
        if (_busy) return;
        Setup = null;
        Message = null;
        Update();
    });

    public ICommand Refresh => AsyncCommand(RefreshAsync);
    public ICommand SignOut => Command(() =>
    {
        if (Till?.HasOpenBill == true) Message = "Finish or discard the current bill before signing out.";
        else { Till?.EndSession(); _actor = null; Till = null; Message = null; }
        Update();
    });
    public Task ActivateAsync(string code) => Run(async () =>
    {
        await app.ActivateAsync(code, DeviceName);
        LoadStaff();
    });

    public Task AuthenticateAsync(string secret, bool password) => Run(async () =>
    {
        LoadStaff();
        if (SelectedStaff is not { } staff) { Message = "Select a staff member."; return; }
        if (Route.Screen != ShellScreen.Login) return;
        if (password)
        {
            await (app.ActorSessions ?? throw new ActorSessionException()).SignInAsync(staff.StaffId, Email, secret, default);
            app.Sync?.RequestPull();
        }
        else
        {
            var result = app.Pins.Unlock(staff.StaffId, secret);
            if (result.Status != PinUnlockStatus.Unlocked)
            {
                Message = result.LockedUntil is { } until ? $"PIN locked until {Karachi(until)}." : "PIN did not match.";
                return;
            }
        }
        var till = checkout(staff);
        await till.LoadAsync();
        Till = till;
        _actor = staff;
    });

    public Task SignInForSetupAsync(string password) => Run(async () =>
    {
        await app.Licenses.RefreshAsync(default);
        if (Route.Screen != ShellScreen.FinishSetup) return;
        var setup = await app.PrepareSetupAsync(Email, password, DeviceName);
        await setup.LoadAsync();
        Setup = setup;
        Message = setup.ErrorMessage ?? (setup.Status == ViewStatus.Empty ? "No active branch is available for this account." : null);
    });

    public Task SelectSetupBranchAsync(Guid branch) => Run(async () =>
    {
        if (Setup is not { } setup || setup.BranchId == branch) return;
        await setup.SelectBranchAsync(branch);
        Message = setup.ErrorMessage;
    });

    public Task CompleteSetupAsync() => Run(async () =>
    {
        await app.Licenses.RefreshAsync(default);
        if (Setup is not { } setup || Route.Screen != ShellScreen.FinishSetup) return;
        if (!await setup.SubmitAsync())
        {
            Message = setup.ErrorMessage ?? "Choose a branch and enter a PC name.";
            return;
        }
        app.SetupCompleted();
        Setup = null;
        LoadStaff();
    });

    public Task RefreshAsync() => Run(async () =>
    {
        if (app.Activation is not null) await app.Licenses.RefreshAsync(default);
        LoadStaff();
        Till?.Refresh();
        if (Till != null) await Till.RefreshTillAsync();
    }, clearMessage: false);

    private void LoadStaff()
    {
        var id = SelectedStaff?.StaffId;
        var next = app.ReadStaff();
        if (Staff.SequenceEqual(next)) return;
        Staff = next;
        SelectedStaff = next.FirstOrDefault(row => row.StaffId == id);
    }

    private async Task Run(Func<Task> action, bool clearMessage = true)
    {
        if (_busy) return;
        _busy = true;
        if (clearMessage) Message = null;
        Update(nameof(Busy));
        try { await action(); }
        catch (Exception error)
        {
            Message = error is ActorSessionException or Salon.Services.Activation.ActivationException or Salon.Services.Setup.FinishSetupException
                ? error.Message : "The operation is unavailable. Check connectivity and try again.";
        }
        finally
        {
            _busy = false;
            if (clearMessage) Update();
            else foreach (var property in new[] { nameof(Busy), nameof(Route), nameof(Staff), nameof(SelectedStaff),
                nameof(Banners), nameof(NetworkStatus), nameof(Message) }) Update(property);
        }
    }
}
