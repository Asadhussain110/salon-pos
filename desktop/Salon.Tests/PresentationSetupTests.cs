using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
using Salon.Services.Activation;
using Salon.Services.Licensing;
using Salon.Services.Setup;
using Salon.ViewModels;
namespace Salon.Tests;
public sealed class PresentationSetupTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "SalonPos55Tests", Guid.NewGuid().ToString("N"));
    private LocalDatabase Open([System.Runtime.CompilerServices.CallerMemberName] string name = "") => LocalDatabase.Open(Path.Combine(_dir, name + ".db"), Path.Combine(_dir, name + ".key"), new XorProtector());
    [Fact(DisplayName = "UXX-04/UXX-03: banners are deterministic, escaped, deduplicated, role-aware and stateful")]
    public void UXX04_Banners_CompositionAndStates()
    {
        var announcement = new SalonAnnouncement(Guid.NewGuid(), "<script>alert(1)</script>", "Body & more", Now, null);
        var notices = new HeartbeatNotices([announcement, announcement], new UpdateNotice("2.0.0", "stable", true, null, null));
        var input = new BannerInputs(new LicenseStateResult(LicenseState.ReadOnly, LicenseState.ReadOnly,
            true, false, false, false, null), false, new ClockDriftResult(true, true), 3, 2, notices);
        var manager = BannerListViewModel.Build(input, true);
        Assert.Equal(["license-read-only", "license-connect", "drift-ack", "unsynced", "dead-letter",
            "update-required", "announcement:" + announcement.Id], manager.Items.Select(item => item.Key));
        var text = string.Join("|", manager.Items.Select(item => item.Text));
        Assert.DoesNotContain("<script>", text); Assert.Contains("&lt;script&gt;", text);
        var helper = BannerListViewModel.Build(input, false);
        Assert.DoesNotContain(helper.Items, item => item.Key == "drift-ack");
        Assert.Contains(helper.Items, item => item.Key == "clock-drift");
        Assert.Equal(ViewStatus.Empty, BannerListViewModel.Build(new BannerInputs(null, false, null, 0, 0, null), false).Status);
        Assert.Equal(ViewStatus.Loading, BannerListViewModel.Loading().Status);
        Assert.Equal(ViewStatus.Error, BannerListViewModel.Error().Status);
        Assert.Equal(ViewStatus.Offline, BannerListViewModel.Offline().Status);
        string Key(LicenseState state, bool suspended = false, bool connect = false)
        {
            var result = new LicenseStateResult(state, state, connect, false, false, false, null);
            return Assert.Single(BannerListViewModel.Build(new BannerInputs(result, suspended, null, 0, 0, null), false).Items).Key;
        }
        Assert.Equal(["license-due-soon", "license-grace", "license-read-only", "license-locked"],
            new[] { Key(LicenseState.DueSoon), Key(LicenseState.Grace), Key(LicenseState.ReadOnly), Key(LicenseState.Locked) });
        Assert.Equal("license-suspended", Key(LicenseState.Active, suspended: true));
        Assert.Equal("license-connect", Key(LicenseState.Active, connect: true));
    }
    [Fact(DisplayName = "D13: finish setup suggests the next free global prefix, queues the central device and activates identity")]
    public async Task D13_FinishSetup_QueuesDevice()
    {
        using var db = Open();
        var branch = Guid.NewGuid(); var otherBranch = Guid.NewGuid();
        var actor = Guid.NewGuid(); var central = Guid.NewGuid();
        using (var context = Context(db))
        {
            context.Branches.AddRange(Branch(branch, "Main"), Branch(otherBranch, "Second"));
            context.Staff.Add(Staff(actor, "owner"));
            context.Devices.Add(Device(Guid.NewGuid(), otherBranch, "D1", false)); // global bill_prefix unique
            context.SaveChanges();
        }
        var service = new FinishSetupService(db, new FakeActivation(central), actor, new FixedTimeProvider(Now));
        Assert.Equal(["Main", "Second"], (await service.LoadBranchesAsync(default)).Select(branch => branch.Name));
        Assert.Equal("D2", await service.SuggestPrefixAsync(branch, default));
        Assert.Equal(new FinishSetupResult(central, branch, "D2", true),
            await service.CompleteAsync(branch, "  Front desk  ", true, default));
        using (var context = Context(db))
        {
            var device = context.Devices.Single(row => row.Id == central);
            Assert.Equal(("Front desk", "windows", true, false),
                (device.Name, device.Platform, device.IsMainTillPc, device.IsRevoked));
            var outbox = context.Outbox.Single(row => row.Table == "devices");
            Assert.Equal(("devices", "insert", central, actor),
                (outbox.Table, outbox.Op, outbox.RecordId, outbox.ActorStaffId));
            Assert.Contains("\"bill_prefix\":\"D2\"", outbox.Payload);
        }
        Assert.Equal(new DeviceIdentity(central, branch, "D2"), DeviceIdentityStore.GetRequired(db));
    }
    [Fact(DisplayName = "D13: helpers cannot finish setup and a branch has at most one main till PC")]
    public async Task D13_FinishSetup_RoleAndMainTillGuards()
    {
        using var db = Open();
        var branch = Guid.NewGuid(); var otherBranch = Guid.NewGuid();
        var owner = Guid.NewGuid(); var manager = Guid.NewGuid(); var helper = Guid.NewGuid();
        using (var context = Context(db))
        {
            context.Branches.AddRange(Branch(branch, "Main"), Branch(otherBranch, "Second"));
            context.Staff.AddRange(Staff(owner, "owner"), Staff(manager, "manager"), Staff(helper, "helper"));
            context.StaffBranches.Add(new StaffBranch(manager, branch));
            context.Devices.Add(Device(Guid.NewGuid(), branch, "D1", true));
            context.SaveChanges();
        }
        var helperService = new FinishSetupService(db, new FakeActivation(Guid.NewGuid()), helper, new FixedTimeProvider(Now));
        await Assert.ThrowsAsync<FinishSetupException>(() => helperService.LoadBranchesAsync(default));
        await Assert.ThrowsAsync<FinishSetupException>(() => helperService.CompleteAsync(branch, "PC", false, default));
        var ownerService = new FinishSetupService(db, new FakeActivation(Guid.NewGuid()), owner, new FixedTimeProvider(Now));
        await Assert.ThrowsAsync<FinishSetupException>(() => ownerService.CompleteAsync(branch, "PC", true, default));
        var managerService = new FinishSetupService(db, new FakeActivation(Guid.NewGuid()), manager, new FixedTimeProvider(Now));
        Assert.Equal("D2", (await managerService.CompleteAsync(branch, "Manager PC", false, default)).BillPrefix);
        await Assert.ThrowsAsync<FinishSetupException>(() => managerService.CompleteAsync(otherBranch, "PC", false, default));
        using var check = Context(db);
        Assert.Equal(2, check.Devices.Count()); // seeded main till and manager's non-main PC only
    }
    [Fact(DisplayName = "D13/UXX-03: finish-setup ViewModel exposes loading, content, empty, error, offline and completed states")]
    public async Task D13_UXX03_FinishSetupStates()
    {
        var branch = new BranchOption(Guid.NewGuid(), "Main");
        var vm = new FinishSetupViewModel(new FakeSetupService([branch]));
        Assert.Equal(ViewStatus.Loading, vm.Status);
        await vm.LoadAsync();
        Assert.Equal(ViewStatus.Content, vm.Status);
        Assert.Equal(branch.Id, vm.BranchId);
        Assert.Equal("D2", vm.SuggestedPrefix);
        vm.DeviceName = "Front desk";
        Assert.True(vm.CanSubmit);
        Assert.True(await vm.SubmitAsync());
        Assert.Equal(ViewStatus.Completed, vm.Status);
        vm.MarkOffline();
        Assert.Equal(ViewStatus.Offline, vm.Status);
        var empty = new FinishSetupViewModel(new FakeSetupService([]));
        await empty.LoadAsync();
        Assert.Equal(ViewStatus.Empty, empty.Status);
        var error = new FinishSetupViewModel(new FakeSetupService([], new FinishSetupException("fixed safe error")));
        await error.LoadAsync();
        Assert.Equal(ViewStatus.Error, error.Status); Assert.Equal("fixed safe error", error.ErrorMessage);
    }
    [Fact(DisplayName = "D13 R5-5: a crash after the device commit but before identity activation is recoverable")]
    public async Task D13_R5_5_CrashAfterDeviceCommit_Recovers()
    {
        using var db = Open();
        var branch = Guid.NewGuid(); var actor = Guid.NewGuid(); var central = Guid.NewGuid();
        using (var context = Context(db))
        {
            context.Branches.Add(Branch(branch, "Main"));
            context.Staff.Add(Staff(actor, "owner"));
            context.Devices.Add(Device(central, branch, "D1", true));
            context.Outbox.Add(OutboxMessage.Create("devices", "insert", central, "{}", actor));
            context.SaveChanges();
        }
        var service = new FinishSetupService(db, new FakeActivation(central), actor, new FixedTimeProvider(Now));
        Assert.Equal(new FinishSetupResult(central, branch, "D1", true),
            await service.CompleteAsync(branch, "Front desk", true, default));
        Assert.Equal(new DeviceIdentity(central, branch, "D1"), DeviceIdentityStore.GetRequired(db));
        using var check = Context(db);
        Assert.Equal(1, check.Devices.Count());
        Assert.Equal(1, check.Outbox.Count(row => row.Table == "devices"));
    }

    [Fact(DisplayName = "D13 R5-5: retrying a completed setup is idempotent and never duplicates the device")]
    public async Task D13_R5_5_RetryAfterIdentity_IsIdempotent()
    {
        using var db = Open();
        var branch = Guid.NewGuid(); var actor = Guid.NewGuid(); var central = Guid.NewGuid();
        using (var context = Context(db))
        {
            context.Branches.Add(Branch(branch, "Main"));
            context.Staff.Add(Staff(actor, "owner"));
            context.SaveChanges();
        }
        var service = new FinishSetupService(db, new FakeActivation(central), actor, new FixedTimeProvider(Now));
        var first = await service.CompleteAsync(branch, "Front desk", true, default);
        Assert.Equal(first, await service.CompleteAsync(branch, "Front desk", true, default));
        using var check = Context(db);
        Assert.Equal(1, check.Devices.Count());
        Assert.Equal(1, check.Outbox.Count(row => row.Table == "devices"));
    }

    [Theory(DisplayName = "D13 R5-5: a thrown fault at every finish-setup step is recoverable")]
    [InlineData(FinishSetupStep.BeforeDeviceCommit)]
    [InlineData(FinishSetupStep.AfterDeviceCommit)]
    [InlineData(FinishSetupStep.BeforeIdentityActivate)]
    [InlineData(FinishSetupStep.AfterIdentityActivate)]
    public async Task D13_R5_5_FaultAtEveryStep_Recovers(FinishSetupStep step)
    {
        using var db = Open();
        var branch = Guid.NewGuid(); var actor = Guid.NewGuid(); var central = Guid.NewGuid();
        using (var context = Context(db))
        {
            context.Branches.Add(Branch(branch, "Main"));
            context.Staff.Add(Staff(actor, "owner"));
            context.SaveChanges();
        }
        var failing = new FinishSetupService(db, new FakeActivation(central), actor,
            new FixedTimeProvider(Now), new ThrowAt(step));
        await Assert.ThrowsAsync<IOException>(() => failing.CompleteAsync(branch, "Front desk", true, default));
        var retry = new FinishSetupService(db, new FakeActivation(central), actor, new FixedTimeProvider(Now));
        Assert.Equal(new FinishSetupResult(central, branch, "D1", true),
            await retry.CompleteAsync(branch, "Front desk", true, default));
        Assert.Equal(new DeviceIdentity(central, branch, "D1"), DeviceIdentityStore.GetRequired(db));
        using var check = Context(db);
        Assert.Equal(1, check.Devices.Count());
        Assert.Equal(1, check.Outbox.Count(row => row.Table == "devices"));
    }

    [Fact(DisplayName = "D13 R5-13: prefix suggestions require the same role and branch access as finish setup")]
    public async Task D13_R5_13_SuggestPrefix_RequiresActorAndBranch()
    {
        using var db = Open();
        var branch = Guid.NewGuid(); var other = Guid.NewGuid();
        var owner = Guid.NewGuid(); var manager = Guid.NewGuid(); var helper = Guid.NewGuid();
        using (var context = Context(db))
        {
            context.Branches.AddRange(Branch(branch, "Main"), Branch(other, "Second"));
            context.Staff.AddRange(Staff(owner, "owner"), Staff(manager, "manager"), Staff(helper, "helper"));
            context.StaffBranches.Add(new StaffBranch(manager, branch));
            context.SaveChanges();
        }
        var helperService = new FinishSetupService(db, new FakeActivation(Guid.NewGuid()), helper, new FixedTimeProvider(Now));
        await Assert.ThrowsAsync<FinishSetupException>(() => helperService.SuggestPrefixAsync(branch, default));
        var managerService = new FinishSetupService(db, new FakeActivation(Guid.NewGuid()), manager, new FixedTimeProvider(Now));
        Assert.Equal("D1", await managerService.SuggestPrefixAsync(branch, default));
        await Assert.ThrowsAsync<FinishSetupException>(() => managerService.SuggestPrefixAsync(other, default));
        var ownerService = new FinishSetupService(db, new FakeActivation(Guid.NewGuid()), owner, new FixedTimeProvider(Now));
        Assert.Equal("D1", await ownerService.SuggestPrefixAsync(other, default));
    }

    [Theory]
    [InlineData("owner")] [InlineData("manager")]
    public async Task D13_P3_DepartedStaffCannotFinish(string role)
    {
        using var db = Open();
        using var c = Context(db);
        var branch = Guid.NewGuid(); var actor = Guid.NewGuid();
        c.Branches.Add(Branch(branch, "Main"));
        c.Staff.Add(Staff(actor, role) with { LeftOn = new DateOnly(2026, 6, 1) });
        c.StaffBranches.Add(new(actor, branch));
        c.SaveChanges();
        var setup = new FinishSetupService(db, new FakeActivation(Guid.NewGuid()), actor, new FixedTimeProvider(Now));
        await Assert.ThrowsAsync<FinishSetupException>(() => setup.LoadBranchesAsync(default));
        await Assert.ThrowsAsync<FinishSetupException>(() => setup.SuggestPrefixAsync(branch, default));
        await Assert.ThrowsAsync<FinishSetupException>(() => setup.CompleteAsync(branch, "PC", true, default));
        Assert.Empty(c.Devices);
    }

    [Fact]
    public async Task D13_RecoveryRechecksChoices()
    {
        using var db = Open(); using var c = Context(db);
        var id = Guid.NewGuid(); var actor = Guid.NewGuid();
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        c.Branches.AddRange(Branch(first, "Main"), Branch(second, "Second"));
        c.Staff.Add(Staff(actor, "owner"));
        c.Devices.Add(new(id, first, "Till", "D1", "windows", true, false, Now, Now));
        c.SaveChanges();
        var setup = new FinishSetupService(db, new FakeActivation(id), actor, new FixedTimeProvider(Now));
        await Assert.ThrowsAsync<FinishSetupException>(() => setup.CompleteAsync(second, "Till", true, default));
        await Assert.ThrowsAsync<FinishSetupException>(() => setup.CompleteAsync(first, "Other", true, default));
        await Assert.ThrowsAsync<FinishSetupException>(() => setup.CompleteAsync(first, "Till", false, default));
        c.Devices.Add(new(Guid.NewGuid(), first, "Conflict", "D2", "windows", true, false, Now, Now));
        c.SaveChanges();
        await Assert.ThrowsAsync<FinishSetupException>(() => setup.CompleteAsync(first, "Till", true, default));
        Assert.Empty(c.LocalDevices);
    }

    private sealed class ThrowAt(FinishSetupStep step) : IFinishSetupFaultHook
    {
        public void Before(FinishSetupStep actual)
        {
            if (actual == step) throw new IOException("injected finish-setup fault");
        }
    }

    private static SalonDbContext Context(LocalDatabase db) => new(db.CreateContextOptions<SalonDbContext>());
    private static Branch Branch(Guid id, string name) => new(id, name, null, null, true, Now, Now);
    private static Staff Staff(Guid id, string role) => new(id, null, role, role, null, null, new DateOnly(2026, 1, 1), null, true, Now, Now);
    private static Device Device(Guid id, Guid branch, string prefix, bool main) => new(id, branch, "PC", prefix, "windows", main, false, Now, Now);
    private sealed class FakeActivation(Guid deviceId) : IActivationStore
    {
        public ValueTask SaveAsync(ActivationState state, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask<ActivationState?> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult<ActivationState?>(new ActivationState("https://salon.example", "anon", "Salon", null, new Dictionary<string, bool>(), "token", deviceId.ToString()));
    }
    private sealed class FakeSetupService(IReadOnlyList<BranchOption> branches, Exception? error = null) : IFinishSetupService
    {
        public Task<IReadOnlyList<BranchOption>> LoadBranchesAsync(CancellationToken ct) =>
            error is null ? Task.FromResult(branches) : Task.FromException<IReadOnlyList<BranchOption>>(error);
        public Task<string> SuggestPrefixAsync(Guid branchId, CancellationToken ct) => Task.FromResult("D2");
        public Task<FinishSetupResult> CompleteAsync(Guid branchId, string deviceName, bool isMainTill, CancellationToken ct) => Task.FromResult(new FinishSetupResult(Guid.NewGuid(), branchId, "D2", isMainTill));
    }
    private sealed class XorProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(value => (byte)(value ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(value => (byte)(value ^ 0xa5)).ToArray();
    }
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
}