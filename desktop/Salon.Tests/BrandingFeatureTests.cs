using Salon.Core;
using Salon.Services.Activation;
using Salon.Services.Setup;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed class BrandingFeatureTests
{
    [Fact(DisplayName = "LIC-07 UXX-03: branding is bounded, escaped and stateful")]
    public void LIC07_Branding_BoundedEscapedStates()
    {
        var vm = BrandingViewModel.From(State("<Salon & Co>", "https://cdn.example/logo.png?a=1&b=2"));
        Assert.Equal(ViewStatus.Content, vm.Status);
        Assert.Equal("<Salon & Co>", vm.DisplayNamePlain);
        Assert.Equal("&lt;Salon &amp; Co&gt;", vm.DisplayName);
        Assert.Equal("https://cdn.example/logo.png?a=1&b=2", vm.LogoUrl);
        Assert.Equal("https://cdn.example/logo.png?a=1&amp;b=2", vm.LogoUrlHtml);
        Assert.Equal(ViewStatus.Empty, BrandingViewModel.From(null).Status);
        Assert.Equal(ViewStatus.Empty, BrandingViewModel.From(State("  ", null)).Status);
        Assert.Equal(ViewStatus.Loading, BrandingViewModel.Loading().Status);
        Assert.Equal(ViewStatus.Error, BrandingViewModel.Error().Status);
        Assert.Equal(ViewStatus.Offline, BrandingViewModel.Offline().Status);
        var longName = BrandingViewModel.From(State(new string('x', 500), null));
        Assert.Equal(BrandingViewModel.MaxDisplayNameLength, longName.DisplayName.Length);
        Assert.Equal(BrandingViewModel.MaxDisplayNameLength, longName.DisplayNamePlain.Length);
    }

    [Theory(DisplayName = "LIC-07: only bounded absolute https logo URLs are exposed")]
    [InlineData("http://cdn.example/logo.png")]
    [InlineData("javascript:alert(1)")]
    [InlineData("//cdn.example/logo.png")]
    [InlineData("/relative.png")]
    [InlineData("https://")]
    [InlineData("")]
    public void LIC07_LogoValidation_RejectsNonHttps(string logo)
    {
        var vm = BrandingViewModel.From(State("Salon", logo));
        Assert.Equal(ViewStatus.Content, vm.Status);
        Assert.Null(vm.LogoUrl);
    }

    [Fact(DisplayName = "LIC-07: an over-length logo URL is rejected")]
    public void LIC07_LogoLength_Bounded()
    {
        var logo = "https://cdn.example/" + new string('a', BrandingViewModel.MaxLogoUrlLength);
        Assert.Null(BrandingViewModel.From(State("Salon", logo)).LogoUrl);
    }

    [Fact(DisplayName = "LIC-08: feature gate allows only known enabled flags")]
    public void LIC08_FeatureGate_KnownOnly()
    {
        var features = new Dictionary<string, bool>
        {
            ["fingerprint"] = true, ["barcode"] = false, ["cash_drawer"] = true,
            ["thermal_printer"] = true, ["inventory"] = true, ["multi_branch"] = true,
            ["unknown_flag"] = true, ["printer_port"] = true
        };
        Assert.True(FeatureFlags.IsEnabled(features, FeatureFlags.Fingerprint));
        Assert.False(FeatureFlags.IsEnabled(features, FeatureFlags.Barcode));
        Assert.True(FeatureFlags.IsEnabled(features, FeatureFlags.CashDrawer));
        Assert.True(FeatureFlags.IsEnabled(features, FeatureFlags.ThermalPrinter));
        Assert.True(FeatureFlags.IsEnabled(features, FeatureFlags.Inventory));
        Assert.True(FeatureFlags.IsEnabled(features, FeatureFlags.MultiBranch));
        Assert.False(FeatureFlags.IsEnabled(features, "unknown_flag"));
        Assert.False(FeatureFlags.IsEnabled(features, "printer_port")); // per-PC hardware choice, not a plan flag
        Assert.False(FeatureFlags.IsEnabled(features, "missing"));
        Assert.False(FeatureFlags.IsEnabled(null, FeatureFlags.Barcode));
        Assert.False(FeatureFlags.IsEnabled(features, null));
    }

    [Fact(DisplayName = "UXX-03: 5.5 banner and finish-setup ViewModels retain all states")]
    public async Task UXX03_55ViewModels_StateSurfaces()
    {
        Assert.Equal(ViewStatus.Loading, BannerListViewModel.Loading().Status);
        Assert.Equal(ViewStatus.Error, BannerListViewModel.Error().Status);
        Assert.Equal(ViewStatus.Offline, BannerListViewModel.Offline().Status);
        Assert.Equal(ViewStatus.Empty, BannerListViewModel.Build(
            new BannerInputs(null, false, null, 0, 0, null), false).Status);
        var vm = new FinishSetupViewModel(new EmptySetup());
        Assert.Equal(ViewStatus.Loading, vm.Status);
        await vm.LoadAsync();
        Assert.Equal(ViewStatus.Empty, vm.Status);
        vm.MarkOffline();
        Assert.Equal(ViewStatus.Offline, vm.Status);
        var error = new FinishSetupViewModel(new EmptySetup(new FinishSetupException("fixed safe error")));
        await error.LoadAsync();
        Assert.Equal(ViewStatus.Error, error.Status);
        Assert.Equal("fixed safe error", error.ErrorMessage);
    }

    [Fact(DisplayName = "LIC-07 SEC-01: branding never exposes activation secrets")]
    public void LIC07_Branding_OmitsActivationSecrets()
    {
        var credentialValue = "token-value-must-not-render";
        var anon = "anon-key-must-not-render";
        var deviceId = "device-id-must-not-render";
        var state = new ActivationState("https://salon.example", anon, "Salon", "https://cdn.example/l.png",
            new Dictionary<string, bool>(), credentialValue, deviceId);
        var vm = BrandingViewModel.From(state);
        var rendered = string.Join("|", vm.Status, vm.DisplayNamePlain, vm.DisplayName, vm.LogoUrl, vm.LogoUrlHtml, vm);
        Assert.DoesNotContain(credentialValue, rendered);
        Assert.DoesNotContain(anon, rendered);
        Assert.DoesNotContain(deviceId, rendered);
    }

    private static ActivationState State(string name, string? logo) =>
        new("https://salon.example", "anon", name, logo, new Dictionary<string, bool>(), "token", Guid.NewGuid().ToString());

    private sealed class EmptySetup(Exception? error = null) : IFinishSetupService
    {
        public Task<IReadOnlyList<BranchOption>> LoadBranchesAsync(CancellationToken ct) =>
            error is null ? Task.FromResult<IReadOnlyList<BranchOption>>([])
                : Task.FromException<IReadOnlyList<BranchOption>>(error);
        public Task<string> SuggestPrefixAsync(Guid branchId, CancellationToken ct) => Task.FromResult("D1");
        public Task<FinishSetupResult> CompleteAsync(Guid branchId, string deviceName, bool isMainTill, CancellationToken ct) =>
            Task.FromResult(new FinishSetupResult(Guid.NewGuid(), branchId, "D1", isMainTill));
    }
}