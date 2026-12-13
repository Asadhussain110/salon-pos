using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Salon.Core;
using Salon.Services.Licensing;

namespace Salon.Services.Activation;

public sealed class ActivationClient(HttpClient http, IActivationStore store, IMachineIdentifierSource identifiers,
    IReadOnlyDictionary<string, byte[]> publicKeysByKid, TimeProvider clock, IMaxSeenUtcStore? maxSeen = null)
{
    public async Task<ActivationState> ActivateAsync(string code, string deviceName, CancellationToken cancellationToken)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(code) || code.Length > 64 || string.IsNullOrWhiteSpace(deviceName) ||
                deviceName.Trim().Length > 100 || deviceName.Any(c => char.IsControl(c) || c is '<' or '>' or '&'))
                throw new ActivationException();
            var request = JsonSerializer.Serialize(new { code, device_name = deviceName.Trim(),
                machine_fingerprint_hash = MachineFingerprint.Compute(identifiers), platform = "windows" });
            using var content = new StringContent(request, Encoding.UTF8, "application/json");
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var message = new HttpRequestMessage(HttpMethod.Post, "functions/v1/activate") { Content = content };
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode) throw new ActivationException();
            using var json = await ParseBounded(response.Content, cancellationToken);
            var root = json.RootElement;
            var branding = root.GetProperty("branding");
            var salonId = Text(root, "salon_id");
            if (!Guid.TryParse(salonId, out var salonGuid)) throw new ActivationException();
            var state = new ActivationState(Text(root, "salon_url"), Text(root, "anon_key"), Text(branding, "display_name"),
                branding.GetProperty("logo_url").GetString(), root.GetProperty("features").Deserialize<Dictionary<string, bool>>()
                ?? throw new ActivationException(), Text(root, "token"), Text(root, "device_id"), salonId);
            if (!ValidSalonUrl(state.SalonUrl) || string.IsNullOrWhiteSpace(state.AnonKey) || !Guid.TryParse(state.DeviceId, out var deviceId))
                throw new ActivationException();
            var payload = LicenseStateMachine.VerifyToken(state.Token, publicKeysByKid);
            var now = clock.GetUtcNow();
            LicenseStateMachine.EnsureIssuedAtNotInFuture(payload, now);
            if (now > payload.ValidUntil || !Guid.TryParse(payload.Device, out var tokenDevice) || tokenDevice != deviceId ||
                !Guid.TryParse(payload.Salon, out var tokenSalon) || tokenSalon != salonGuid ||
                !string.Equals(payload.DisplayName, state.DisplayName, StringComparison.Ordinal) || !SameFeatures(payload.Features, state.Features))
                throw new ActivationException();
            await store.SaveAsync(state, cancellationToken);
            if (maxSeen is not null)
            {
                try
                {
                    // R5-2: activation is the production caller of InitializeAsync.
                    await maxSeen.InitializeAsync(clock.GetUtcNow(), cancellationToken);
                    state = state with { MaxSeenInitialized = true };
                    await store.SaveAsync(state, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch
                {
                    // The activation record is durable; the first licence evaluation
                    // performs the same safe repair if initialization did not finish.
                }
            }
            return state;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (ActivationException) { throw; }
        catch { throw new ActivationException(); }
    }

    private static async Task<JsonDocument> ParseBounded(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > 65536) throw new ActivationException();
        await using var input = await content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await input.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;
            if (output.Length + read > 65536) throw new ActivationException();
            output.Write(buffer, 0, read);
        }
        return JsonDocument.Parse(output.ToArray());
    }

    private static string Text(JsonElement row, string name) => row.GetProperty(name).GetString() ?? throw new ActivationException();
    private static bool SameFeatures(IReadOnlyDictionary<string, bool> signed, IReadOnlyDictionary<string, bool> returned) =>
        signed.Count == returned.Count && signed.All(pair => returned.TryGetValue(pair.Key, out var value) && value == pair.Value);
    private static bool ValidSalonUrl(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));
}
