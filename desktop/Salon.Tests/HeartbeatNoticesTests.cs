using System.Text;
using System.Text.Json;
using Salon.Core;
using Salon.Services.Activation;
using Salon.Services.Licensing;

namespace Salon.Tests;

/// <summary>LIC-09/UXX-04: heartbeat announcement and update-notice data for the 5.5 banner ViewModels.</summary>
public sealed class HeartbeatNoticesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 2, TimeSpan.Zero);
    private static readonly JsonDocument Vector = JsonDocument.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "TestVectors", "deno_license_token.json")));

    [Fact(DisplayName = "LIC-09 UXX-04: this salon's and global announcements parse sanitized; other salon, expired, future and malformed entries are dropped")]
    public async Task LIC09_UXX04_Announcements_FilteredSanitizedEscaped()
    {
        var result = await SendAsync($$"""
            {"id":"c1c1c1c1-c1c1-c1c1-c1c1-c1c1c1c1c1c1","title":"Salon\u0007 <b>Hi</b>\t\u202E","body":"Line\nbreak <i>body</i>","target_salon_id":"11111111-1111-1111-1111-111111111111","starts_at":"2026-11-25T11:00:00Z","ends_at":null},
            {"id":"c5c5c5c5-c5c5-c5c5-c5c5-c5c5c5c5c5c5","title":"For every salon","body":"global","target_salon_id":null,"starts_at":"2026-11-25T11:00:00Z","ends_at":null},
            {"id":"c2c2c2c2-c2c2-c2c2-c2c2-c2c2c2c2c2c2","title":"Other","body":"other","target_salon_id":"99999999-9999-9999-9999-999999999999","starts_at":"2026-11-25T11:00:00Z","ends_at":null},
            {"id":"c3c3c3c3-c3c3-c3c3-c3c3-c3c3c3c3c3c3","title":"Expired","body":"old","target_salon_id":null,"starts_at":"2026-11-25T10:00:00Z","ends_at":"2026-11-25T11:00:00Z"},
            {"id":"c4c4c4c4-c4c4-c4c4-c4c4-c4c4c4c4c4c4","title":"Future","body":"soon","target_salon_id":null,"starts_at":"2026-11-25T13:00:00Z","ends_at":null},
            {"id":"not-a-guid","title":"Malformed","body":"x","target_salon_id":null,"starts_at":"2026-11-25T11:00:00Z","ends_at":null},
            {"title":"Missing id","body":"x","target_salon_id":null,"starts_at":"2026-11-25T11:00:00Z","ends_at":null}
            """, null);
        Assert.Equal(2, result.Notices.Announcements.Count);
        var announcement = Assert.Single(result.Notices.Announcements, a => a.Id == new Guid("c1c1c1c1-c1c1-c1c1-c1c1-c1c1c1c1c1c1"));
        Assert.Equal("Salon <b>Hi</b>", announcement.Title);      // control and format characters stripped
        Assert.Equal("Linebreak <i>body</i>", announcement.Body);
        Assert.Equal("Salon &" + "lt;b&" + "gt;Hi&" + "lt;/b&" + "gt;", announcement.TitleHtml); // HTML-escaped display output
        Assert.Equal("Linebreak &" + "lt;i&" + "gt;body&" + "lt;/i&" + "gt;", announcement.BodyHtml);
        Assert.Equal(DateTimeOffset.Parse("2026-11-25T11:00:00Z"), announcement.StartsAt);
        Assert.Null(announcement.EndsAt);
        Assert.Contains(result.Notices.Announcements, a => a.Title == "For every salon"); // null target = all salons
        Assert.False(result.Notices.MustUpdateAtNextIdle);
        Assert.DoesNotContain(Token(), result.Notices.ToString());
    }

    [Fact(DisplayName = "LIC-09 UXX-04: announcements are bounded in count and length")]
    public async Task LIC09_UXX04_Announcements_BoundedCountAndLength()
    {
        var longBody = new string('b', 4400); // stays under the client's real 256 KB heartbeat bound
        var filler = string.Join(",", Enumerable.Range(0, 52).Select(i =>
            $$"""{"id":"{{new Guid(i, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1)}}","title":"t{{i}}","body":"{{longBody}}","target_salon_id":null,"starts_at":"2026-11-25T11:00:00Z","ends_at":null}"""));
        var result = await SendAsync(filler, null);
        Assert.Equal(50, result.Notices.Announcements.Count);   // server limit mirrored client-side
        Assert.All(result.Notices.Announcements, a => Assert.Equal(4000, a.Body.Length));
    }

    [Theory(DisplayName = "LIC-09 UXX-04: min_required release sets the must-update-at-next-idle flag; unverified sha/signature pass through")]
    [InlineData("stable", true, "2.0.0", "stored-sha", "stored-sig", true)]
    [InlineData("stable", false, "2.0.0", "stored-sha", "stored-sig", false)]
    [InlineData("beta", true, "2.1.0-beta.1", null, null, true)]
    public async Task LIC09_UXX04_MinRequiredRelease_SetsIdleUpdateFlag(string channel, bool minRequired, string version, string? sha, string? sig, bool expected)
    {
        var result = await SendAsync("[]", Release(version, channel, minRequired, sha, sig));
        Assert.Equal(expected, result.Notices.MustUpdateAtNextIdle);
        var release = result.Notices.Release!;
        Assert.Equal(version, release.Version); Assert.Equal(channel, release.Channel);
        Assert.Equal(sha, release.Sha256); Assert.Equal(sig, release.Signature); // unverified passthrough (slice 11)
    }

    [Fact(DisplayName = "LIC-09 UXX-04: malformed or over-length release fields are dropped, never truncated into other values")]
    public async Task LIC09_UXX04_MalformedRelease_DroppedNotFatal()
    {
        var result = await SendAsync("[]", Release("bad version!", "stable", true, null, null));
        Assert.Null(result.Notices.Release); Assert.False(result.Notices.MustUpdateAtNextIdle);
        result = await SendAsync("[]", Release("2.0.0", "canary", true, null, null));
        Assert.Null(result.Notices.Release); Assert.False(result.Notices.MustUpdateAtNextIdle);
        result = await SendAsync("[]", Release(new string('a', 40), "stable", true, null, null)); // over-length version: dropped
        Assert.Null(result.Notices.Release); Assert.False(result.Notices.MustUpdateAtNextIdle);
        result = await SendAsync("[]", Release("2.0.0", "stable", true, new string('s', 129), null)); // over-length sha256: absent, not truncated
        Assert.True(result.Notices.MustUpdateAtNextIdle); Assert.Null(result.Notices.Release!.Sha256);
    }

    [Fact(DisplayName = "LIC-09 UXX-04: malformed containers are dropped, not fatal, when Parse is called directly")]
    public void LIC09_UXX04_MalformedContainers_DroppedNotFatal()
    {
        using var document = JsonDocument.Parse("""{"release":null}""");
        var notices = HeartbeatNotices.Parse(document.RootElement, "11111111-1111-1111-1111-111111111111", new FixedTimeProvider(Now));
        Assert.Empty(notices.Announcements); Assert.Null(notices.Release); Assert.False(notices.MustUpdateAtNextIdle);
    }

    [Fact(DisplayName = "LIC-09 R5-11: an omitted target_salon_id is a global announcement")]
    public void LIC09_R5_11_OmittedTarget_IsGlobal()
    {
        using var document = JsonDocument.Parse("""
            {"announcements":[
              {"id":"c5c5c5c5-c5c5-c5c5-c5c5-c5c5c5c5c5c5","title":"For every salon","body":"global","starts_at":"2026-11-25T11:00:00Z","ends_at":null}
            ],"release":null}
            """);
        var notices = HeartbeatNotices.Parse(document.RootElement,
            "11111111-1111-1111-1111-111111111111", new FixedTimeProvider(Now));
        Assert.Equal("For every salon", Assert.Single(notices.Announcements).Title);
    }

    private static async Task<HeartbeatResult> SendAsync(string announcements, string? release)
    {
        var handler = new StubHandler(Response(announcements, release));
        var store = new MemoryStore(State(Token()));
        return await new HeartbeatClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") },
            store, Keys(), new FixedTimeProvider(Now), "1.2.3").SendAsync(new HeartbeatHealth(0, 0, 1, null, null), CancellationToken.None);
    }
    private static string Release(string version, string channel, bool minRequired, string? sha, string? sig) => $$"""
        {"platform":"windows","version":{{Json(version)}},"channel":{{Json(channel)}},"min_required":{{minRequired.ToString().ToLowerInvariant()}},"release_notes":null,"download_url":null,"sha256":{{Json(sha)}},"signature":{{Json(sig)}},"rollout_percent":100,"published_at":"2026-11-25T11:00:00Z"}
        """;
    private static string Json(string? value) => value is null ? "null" : JsonSerializer.Serialize(value);
    private static Dictionary<string, byte[]> Keys() => new()
    {
        [Vector.RootElement.GetProperty("heartbeat_kid").GetString()!] = Base64Url(Vector.RootElement.GetProperty("heartbeat_public_key").GetString()!),
    };
    private static ActivationState State(string token) => new("http://127.0.0.1:3001", "test-public-anon", "Heartbeat Salon", null,
        new Dictionary<string, bool> { ["barcode"] = true }, token, "22222222-2222-2222-2222-222222222222");
    private static string Token() => Vector.RootElement.GetProperty("heartbeat_token").GetString()!;
    private static string Response(string announcements, string? release) => $$"""
        {"token":{{Json(Token())}},"server_time":"2026-11-25T12:00:00.000Z","branding":{"display_name":"Heartbeat Salon","logo_url":null},"features":{"barcode":true},"state":"active","announcements":[{{announcements}}],"release":{{release ?? "null"}},"support_grant_active":false}
        """;
    private static byte[] Base64Url(string value) => Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/') + new string('=', (4 - value.Length % 4) % 4));

    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
    private sealed class MemoryStore(ActivationState state) : IActivationStore
    {
        public ActivationState? Current { get; private set; } = state;
        public ValueTask SaveAsync(ActivationState state, CancellationToken cancellationToken) { Current = state; return ValueTask.CompletedTask; }
        public ValueTask<ActivationState?> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Current);
    }
}
