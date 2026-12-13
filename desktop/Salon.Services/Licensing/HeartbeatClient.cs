using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Salon.Core;
using Salon.Services.Activation;
using Salon.Sync;

namespace Salon.Services.Licensing;

public sealed class HeartbeatException() : InvalidOperationException("Heartbeat failed. Try again later.");
public sealed record HeartbeatHealth(int PendingSyncCount, int ErrorCount24h, double LocalDbSizeMb,
    DateTimeOffset? LastBackupAt, string? LastBackupStatus);
public sealed record HeartbeatResult(ActivationState Activation, DateTimeOffset ServerTimeUtc, TimeSpan ServerMinusLocal,
    HeartbeatNotices Notices);

public interface IHeartbeatClient { Task<HeartbeatResult> SendAsync(HeartbeatHealth health, CancellationToken cancellationToken); }

public sealed class HeartbeatClient(HttpClient http, IActivationStore store,
    IReadOnlyDictionary<string, byte[]> publicKeysByKid, TimeProvider clock, string appVersion) : IHeartbeatClient
{
    public async Task<HeartbeatResult> SendAsync(HeartbeatHealth health, CancellationToken cancellationToken)
    {
        try
        {
            var current = await store.LoadAsync(cancellationToken) ?? throw new HeartbeatException();
            var currentPayload = LicenseStateMachine.VerifyToken(current.Token, publicKeysByKid);
            var sentAt = clock.GetUtcNow();
            Validate(health, appVersion, sentAt);
            var request = JsonSerializer.Serialize(new
            {
                token = current.Token, app_version = appVersion, platform = "windows",
                pending_sync_count = health.PendingSyncCount,
                local_clock = Utc(sentAt), error_count_24h = health.ErrorCount24h,
                local_db_size_mb = health.LocalDbSizeMb, last_backup_at = health.LastBackupAt is { } backup ? Utc(backup) : null,
                last_backup_status = health.LastBackupStatus
            });
            using var message = new HttpRequestMessage(HttpMethod.Post, "functions/v1/heartbeat")
            {
                Content = new StringContent(request, Encoding.UTF8, new MediaTypeHeaderValue("application/json"))
            };
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var receivedAt = clock.GetUtcNow();
            if (!response.IsSuccessStatusCode) throw new HeartbeatException();
            using var json = await ParseBounded(response.Content, cancellationToken);
            var result = await Validated(json.RootElement, current, currentPayload, sentAt, receivedAt, cancellationToken);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (HeartbeatException) { throw; }
        catch { throw new HeartbeatException(); }
    }

    private async Task<HeartbeatResult> Validated(JsonElement root, ActivationState current, LicensePayload currentPayload,
        DateTimeOffset sentAt, DateTimeOffset receivedAt, CancellationToken cancellationToken)
    {
        var token = Text(root, "token");
        var serverTime = root.GetProperty("server_time").GetDateTimeOffset();
        if (serverTime.Offset != TimeSpan.Zero || !root.GetProperty("announcements").ValueKind.Equals(JsonValueKind.Array) ||
            root.GetProperty("release").ValueKind is not (JsonValueKind.Object or JsonValueKind.Null) ||
            root.GetProperty("support_grant_active").ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new HeartbeatException();
        var branding = root.GetProperty("branding");
        var displayName = Text(branding, "display_name");
        var logo = branding.GetProperty("logo_url");
        if (logo.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) throw new HeartbeatException();
        var features = root.GetProperty("features").Deserialize<Dictionary<string, bool>>() ?? throw new HeartbeatException();
        var payload = LicenseStateMachine.VerifyToken(token, publicKeysByKid);
        LicenseStateMachine.EnsureIssuedAtNotInFuture(payload, clock.GetUtcNow());
        LicenseStateMachine.EnsureIssuedAtNotInFuture(payload, serverTime);
        var expectedState = LicenseStateMachine.StateFromTokenDates(payload, serverTime).ToString().ToLowerInvariant();
        if (expectedState == "duesoon") expectedState = "due_soon";
        if (payload.Device != current.DeviceId || payload.Salon != currentPayload.Salon || payload.IssuedAt < currentPayload.IssuedAt ||
            (payload.IssuedAt == currentPayload.IssuedAt && !string.Equals(token, current.Token, StringComparison.Ordinal)) ||
            payload.DisplayName != displayName || !SameFeatures(payload.Features, features) ||
            payload.ValidUntil <= serverTime || Text(root, "state") != expectedState) throw new HeartbeatException();
        var updated = current with { Token = token, DisplayName = displayName, LogoUrl = logo.GetString(), Features = features };
        await store.SaveAsync(updated, cancellationToken);
        var notices = HeartbeatNotices.Parse(root, currentPayload.Salon, clock);
        return new HeartbeatResult(updated, serverTime, ClockDrift.FromServerTime(serverTime, sentAt, receivedAt) ?? throw new HeartbeatException(), notices);
    }

    private static void Validate(HeartbeatHealth health, string version, DateTimeOffset now)
    {
        if (health.PendingSyncCount is < 0 or > 1_000_000_000 || health.ErrorCount24h is < 0 or > 1_000_000_000 ||
            !double.IsFinite(health.LocalDbSizeMb) || health.LocalDbSizeMb is < 0 or > 1_000_000_000 ||
            health.LastBackupStatus is not ("success" or "failed" or null) || health.LastBackupAt.HasValue != (health.LastBackupStatus is not null) ||
            health.LastBackupAt > now.AddMinutes(5) ||
            string.IsNullOrEmpty(version) || version.Length > 32 || !char.IsAsciiLetterOrDigit(version[0]) ||
            version.Skip(1).Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))) throw new HeartbeatException();
    }

    private static async Task<JsonDocument> ParseBounded(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > 262144) throw new HeartbeatException();
        await using var input = await content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await input.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;
            if (output.Length + read > 262144) throw new HeartbeatException();
            output.Write(buffer, 0, read);
        }
        return JsonDocument.Parse(output.ToArray());
    }

    private static string Utc(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
    private static string Text(JsonElement row, string name) => row.GetProperty(name).GetString() ?? throw new HeartbeatException();
    private static bool SameFeatures(IReadOnlyDictionary<string, bool> signed, IReadOnlyDictionary<string, bool> returned) =>
        signed.Count == returned.Count && signed.All(pair => returned.TryGetValue(pair.Key, out var value) && value == pair.Value);
}
