using System.Net;
using Salon.Services.Activation;

namespace Salon.ViewModels;

/// <summary>
/// LIC-07/UXX-03: bounded, escaped branding for the title bar, login and receipt
/// header fallback. The ViewModel never fetches the logo; it exposes a validated
/// HTTPS URL for the platform image loader.
/// </summary>
public sealed class BrandingViewModel
{
    public const int MaxDisplayNameLength = 120;
    public const int MaxLogoUrlLength = 2048;

    private BrandingViewModel(ViewStatus status, string displayNamePlain = "", string? logoUrl = null, string? logoUrlHtml = null)
    {
        Status = status;
        DisplayNamePlain = displayNamePlain;
        DisplayName = WebUtility.HtmlEncode(displayNamePlain);
        LogoUrl = logoUrl;
        LogoUrlHtml = logoUrlHtml;
    }

    public ViewStatus Status { get; }
    /// <summary>Plain bounded display name for WPF text (TextBlock/title bar/receipt fallback).</summary>
    public string DisplayNamePlain { get; }
    /// <summary>HTML-escaped display name for HTML/markup contexts.</summary>
    public string DisplayName { get; }
    public string? LogoUrl { get; }
    public string? LogoUrlHtml { get; }

    public static BrandingViewModel Loading() => new(ViewStatus.Loading);
    public static BrandingViewModel Error() => new(ViewStatus.Error);
    public static BrandingViewModel Offline() => new(ViewStatus.Offline);

    public static BrandingViewModel From(ActivationState? state)
    {
        var name = state?.DisplayName?.Trim() ?? "";
        if (name.Length == 0) return new BrandingViewModel(ViewStatus.Empty);
        if (name.Length > MaxDisplayNameLength) name = name[..MaxDisplayNameLength];
        var logo = ValidHttpsLogo(state!.LogoUrl) ? state.LogoUrl : null;
        return new BrandingViewModel(ViewStatus.Content, name,
            logo, logo is null ? null : WebUtility.HtmlEncode(logo));
    }

    public static bool ValidHttpsLogo(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= MaxLogoUrlLength &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
}