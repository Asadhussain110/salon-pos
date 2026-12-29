using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class AppCompositionTests
{
    [Theory(DisplayName = "FIN-14 FIN-17 UXX-03: current role controls money menu and session")]
    [InlineData("helper")] [InlineData("manager")] [InlineData("owner")]
    public async Task FIN14_MoneyRoute(string role)
    {
        var actor = Guid.NewGuid(); var branch = Guid.NewGuid();
        var licenses = new FakeLicenses();
        using var api = new SetupHandler(actor, Guid.NewGuid(), branch) { SubjectMatches = true };
        using var http = new HttpClient(api);
        await using var app = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), actor, centralHttp: http, licenses: licenses);
        var hardware = app.CreateCheckoutHardware(_ => false, null, () => false, () => false, (_, _, _, _) => { }, new TestOutput());
        var shell = new ShellViewModel(app, staff => new(app, staff, hardware)) { Email = "fixture@example.test" };
        await shell.SignInForSetupAsync("fixture-password");
        shell.Setup!.DeviceName = "Till"; shell.Setup.IsMainTill = true;
        await shell.CompleteSetupAsync();
        using var db = new SalonDbContext(app.Database.CreateContextOptions<SalonDbContext>());
        db.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, role));
        await shell.RefreshAsync();
        shell.SelectedStaff = Assert.Single(shell.Staff);
        await shell.AuthenticateAsync("fixture-password", true);
        var screen = Assert.IsType<CheckoutScreenViewModel>(shell.Till);
        var money = Assert.IsType<MoneyScreenViewModel>(screen.Money);
        Assert.Contains("Dues", money.Menu);
        Assert.Equal(role == "owner", money.Menu.Contains("Salary"));
        Assert.Equal(role == "owner", money.Menu.Contains("Write-off"));
        Assert.Equal(role != "helper", money.Menu.Contains("Purchases"));
        Assert.Equal(role != "helper", money.Menu.Contains("Advances"));
        Assert.Equal(role == "helper", money.Menu.Contains("Cash payout"));
        money.Activate();
        foreach (var route in money.Menu)
        {
            await money.Loaded;
            money.Page = route;
            await money.Loaded;
            Assert.Equal(route, money.Page);
            Assert.Null(money.Message);
            Assert.NotEmpty(money.Fields);
        }
        money.Page = "Salary";
        Assert.Equal(role == "owner", money.Page == "Salary");
        licenses.Current = FakeLicenses.ReadOnly;
        await shell.RefreshAsync();
        Assert.False(screen.Money!.CanWrite);
        db.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, "helper"));
        await shell.RefreshAsync();
        Assert.DoesNotContain("Salary", screen.Money!.Menu);
        shell.SignOut.Execute(null);
        Assert.Null(screen.Money);
        Assert.Empty(money.Fields);
    }
}

public sealed partial class CheckoutSaveTests
{
    [Fact(DisplayName = "FIN-09 FIN-10 FIN-11 UXX-01 UXX-02: immutable review, cancelled and duplicate submissions")]
    public async Task FIN09_MoneyConfirmation()
    {
        using var db = Open("review"); var f = SeedWithTill(db);
        var screen = new MoneyScreenViewModel(Expenses(db, f.Actor), "owner", () => true,
            new FakeActorSessions(), new RecordingRestClient(), _ => { });
        screen.Page = "Expenses";
        var fields = screen.Fields;
        fields[1].Text = "Tea"; fields[2].Text = "123456.25";
        await screen.ConfirmAsync();
        Assert.Empty(Expenses(db, f.Actor).Rows);
        screen.Review.Execute(null);
        Assert.Contains("1,23,456.25", screen.Summary);
        screen.Cancel.Execute(null);
        await screen.ConfirmAsync();
        Assert.Empty(Expenses(db, f.Actor).Rows);
        screen.Review.Execute(null);
        fields[2].Text = "1";
        await Task.WhenAll(screen.ConfirmAsync(), screen.ConfirmAsync());
        Assert.Equal(123456.25m, Assert.Single(Expenses(db, f.Actor).Rows).Amount);
        Assert.Contains(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(Now, "Asia/Karachi").ToString("dd/MM/yyyy hh:mm tt",
            System.Globalization.CultureInfo.InvariantCulture), Assert.Single(screen.History));
    }

    [Fact(DisplayName = "FIN-12 FIN-13: review equipment and partial supplier settlement")]
    public async Task FIN12_MoneyPurchase()
    {
        using var db = Open("equipment-ui"); var f = SeedWithTill(db); var vm = Expenses(db, f.Actor);
        var screen = new MoneyScreenViewModel(vm, "manager", () => true, new FakeActorSessions(), new RecordingRestClient(), _ => { });
        screen.Page = "Suppliers"; screen.Fields[1].Text = "Supply";
        screen.Review.Execute(null); await screen.ConfirmAsync();
        Assert.Single(vm.Suppliers);
        screen.Page = "Purchases";
        var input = screen.Fields;
        input[2].Text = "Dryer"; input[3].Selected = input[3].Choices!.Last();
        input[4].Text = "2"; input[5].Text = "50.25";
        screen.Review.Execute(null);
        Assert.Contains("100.50", screen.Summary);
        await screen.ConfirmAsync();
        Assert.Equal("equipment", Assert.Single(vm.Items(Assert.Single(vm.Invoices).Order.Id)).Category);
        screen.Page = "Pay supplier"; screen.Fields[1].Text = "20";
        screen.Review.Execute(null); await screen.ConfirmAsync();
        Assert.Equal(80.5m, Assert.Single(vm.SupplierBalances).Remaining);
    }

    [Fact(DisplayName = "FIN-14 FIN-15: reminder, partial receipt, owner write-off and empty list")]
    public async Task FIN15_MoneyDues()
    {
        using var db = Open("dues-ui"); var f = Seed(db);
        OnCredit(db, f, 3);
        string? url = null;
        var vm = Expenses(db, f.Actor);
        var screen = new MoneyScreenViewModel(vm, "owner", () => true,
            new FakeActorSessions(), new RecordingRestClient(), link => url = link);
        screen.Page = "Dues";
        Assert.Contains(screen.History, x => x.Contains("3 days"));
        screen.Extra!.Execute(null);
        Assert.StartsWith("https://wa.me/", url);
        screen.Fields[3].Text = "250"; screen.Fields[4].Selected = screen.Fields[4].Choices![1];
        screen.Review.Execute(null); await screen.ConfirmAsync();
        Assert.Equal(750, Assert.Single(vm.Dues()).Amount);
        screen.Page = "Write-off"; screen.Fields[3].Text = "750";
        screen.Review.Execute(null); await screen.ConfirmAsync();
        Assert.Single(vm.Dues());
        screen.Fields[4].Text = "Approved loss";
        screen.Review.Execute(null); await screen.ConfirmAsync();
        Assert.Empty(vm.Dues()); Assert.True(screen.Empty);
    }


    [Fact(DisplayName = "FIN-16 FIN-17: advance, frozen net salary and same request after response loss")]
    public async Task FIN17_MoneyRetry()
    {
        using var db = Open("retry-ui"); var f = Seed(db);
        var rest = new RecordingRestClient { Failure = _ => new HttpRequestException() };
        var screen = new MoneyScreenViewModel(Expenses(db, f.Actor), "owner", () => true,
            new FakeActorSessions().Add(f.Actor), rest, _ => { });
        screen.Page = "Advances";
        screen.Fields[1].Text = "100"; screen.Fields[2].Selected = screen.Fields[2].Choices![1];
        screen.Review.Execute(null); await screen.ConfirmAsync();
        using var c = Context(db); Assert.Single(c.StaffAdvances);
        screen.Page = "Salary";
        var fields = screen.Fields;
        fields[2].Text = "500"; fields[3].Text = "100"; fields[4].Selected = fields[4].Choices![1];
        screen.Review.Execute(null); Assert.Contains("400", screen.Summary);
        await Task.WhenAll(screen.ConfirmAsync(), screen.ConfirmAsync());
        Assert.Single(rest.Batches);
        Assert.False(screen.CanCancel); Assert.True(screen.Reviewing);
        screen.Cancel.Execute(null); screen.Page = "Expenses"; Assert.Equal("Salary", screen.Page);
        fields[2].Text = "2000"; rest.Failure = null;
        await screen.ConfirmAsync();
        Assert.False(screen.Reviewing);
        Assert.Equal(rest.Batches[0].Payloads.Single(), rest.Batches[1].Payloads.Single());
    }


    [Fact(DisplayName = "FIN-09 FIN-10 FIN-11: helper codes, owner category, invalid date and residual payable")]
    public async Task FIN11_MoneyPayable()
    {
        using var db = Open("payables-ui"); var f = SeedWithTill(db); var service = Expenses(db, f.Actor);
        MoneyScreenViewModel Screen(string role) => new(service, role, () => true,
            new FakeActorSessions(), new RecordingRestClient(), _ => { });
        var helper = Screen("helper"); helper.Activate();
        Assert.Equal(3, helper.Fields.Count); Assert.Equal(5, helper.Fields[0].Choices!.Length);
        var owner = Screen("owner");
        owner.Page = "Categories"; owner.Fields[0].Text = "5650"; owner.Fields[1].Text = "Uniforms";
        owner.Review.Execute(null); await owner.ConfirmAsync();
        owner.Page = "Expenses";
        var form = owner.Fields;
        form[0].Selected = form[0].Choices!.Single(x => x.Label.Contains("5650"));
        form[1].Text = "Aprons"; form[2].Text = "300"; form[3].Selected = form[3].Choices!.Last();
        form[4].Text = "31/02/2027"; owner.Review.Execute(null);
        Assert.False(owner.Reviewing); Assert.NotNull(owner.Message);
        form[4].Text = "31/12/2027"; owner.Review.Execute(null); await owner.ConfirmAsync();
        owner.Page = "Payables"; owner.Fields[1].Text = "100";
        owner.Review.Execute(null); await owner.ConfirmAsync();
        Assert.Contains("200", Assert.Single(owner.History));
        owner.Fields[1].Text = "200.01"; owner.Review.Execute(null); await owner.ConfirmAsync();
        Assert.NotNull(owner.Message); Assert.Equal(200, Assert.Single(service.Payables).Remaining);
    }

}
