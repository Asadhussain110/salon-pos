using System.Net;
using Salon.Core;
using Salon.Services.Licensing;
namespace Salon.ViewModels;
public enum ViewStatus { Loading, Content, Empty, Error, Offline, Completed }
public sealed record BannerItem(string Key, string Text);
public sealed record BannerInputs(LicenseStateResult? License, bool Suspended, ClockDriftResult? Drift,
    int UnsyncedCount, int DeadLetterCount, HeartbeatNotices? Notices);
/// <summary>
/// UXX-04/UXX-03: deterministic, de-duplicated banners. Dynamic values are numeric, fixed
/// enum-driven templates, or the already-escaped 5.2c notice output (never raw text).
/// </summary>
public sealed class BannerListViewModel
{
    private BannerListViewModel(ViewStatus status, IReadOnlyList<BannerItem>? items = null)
    {
        Status = status;
        Items = items ?? [];
    }
    public ViewStatus Status { get; } public IReadOnlyList<BannerItem> Items { get; }
    public static BannerListViewModel Loading() => new(ViewStatus.Loading);
    public static BannerListViewModel Error() => new(ViewStatus.Error);
    public static BannerListViewModel Offline() => new(ViewStatus.Offline);
    public static BannerListViewModel Build(BannerInputs input, bool isManagerOrOwner)
    {
        ArgumentNullException.ThrowIfNull(input);
        var items = new List<BannerItem>();
        void Add(string key, string text) { if (items.All(item => item.Key != key)) items.Add(new BannerItem(key, text)); }
        if (input.Suspended) Add("license-suspended", "License suspended. Contact support.");
        else if (input.License is { } license)
        {
            var state = license.EffectiveState switch
            {
                LicenseState.DueSoon => ("license-due-soon", "License payment is due soon."),
                LicenseState.Grace => ("license-grace", "License payment is overdue. Renew soon."),
                LicenseState.ReadOnly => ("license-read-only", "License expired. The salon is read-only."),
                LicenseState.Locked => ("license-locked", "License locked. Renew to continue."), _ => (null, null)
            };
            if (state.Item1 is not null) Add(state.Item1, state.Item2!);
        }
        if (input.License?.IsClockRollback == true) Add("clock-rollback", "Fix the PC date/time before checkout.");
        if (input.License?.ConnectToInternetBanner == true)
            Add("license-connect", "Connect to the internet to refresh the license.");
        if (input.Drift is { } drift)
        {
            if (drift.ManagerDriftAcknowledgementRequired)
                Add(isManagerOrOwner ? "drift-ack" : "clock-drift", isManagerOrOwner
                    ? "Clock drift is over 30 minutes. Manager acknowledgement is required today."
                    : "PC clock differs from server time by over 2 minutes.");
            else if (drift.ClockDriftBanner)
                Add("clock-drift", "PC clock differs from server time by over 2 minutes.");
        }
        if (input.UnsyncedCount > 0) Add("unsynced", $"Unsynced records: {input.UnsyncedCount}.");
        if (input.DeadLetterCount > 0) Add("dead-letter", $"Records needing sync review: {input.DeadLetterCount}.");
        if (input.Notices?.Release is { } release)
        {
            if (release.MinRequired) Add("update-required", "A required update will be applied at the next idle moment.");
            else Add("update-available", $"Update {WebUtility.HtmlEncode(release.Version)} is available.");
        }
        if (input.Notices is { } notices)
            foreach (var announcement in notices.Announcements)
                Add("announcement:" + announcement.Id, $"{announcement.TitleHtml}: {announcement.BodyHtml}");
        return new BannerListViewModel(items.Count == 0 ? ViewStatus.Empty : ViewStatus.Content, items);
    }
}