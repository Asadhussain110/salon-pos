using System.Text.Json;
using Salon.Core;

namespace Salon.Tests;

// LIC-02: Deno issuer, activate/heartbeat/create-staff-login flows and the existing NSec verifier share committed public test vectors.
public class DenoLicenseTokenTests
{
    [Fact]
    public void LIC02_DenoSignedVector_VerifiesAndTamperWrongKidFail()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestVectors", "deno_license_token.json");
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        var root = json.RootElement;
        var token = root.GetProperty("token").GetString()!;
        var keys = new Dictionary<string, byte[]>
        {
            [root.GetProperty("kid").GetString()!] = Base64Url(root.GetProperty("public_key").GetString()!),
            [root.GetProperty("handler_kid").GetString()!] = Base64Url(root.GetProperty("handler_public_key").GetString()!),
            [root.GetProperty("heartbeat_kid").GetString()!] = Base64Url(root.GetProperty("heartbeat_public_key").GetString()!),
            [root.GetProperty("staff_kid").GetString()!] = Base64Url(root.GetProperty("staff_public_key").GetString()!)
        };
        var payload = LicenseStateMachine.VerifyToken(token, keys);
        Assert.Equal("Test Salon", payload.DisplayName);
        Assert.Equal(payload.IssuedAt.AddDays(14), payload.ValidUntil);
        var handlerPayload = LicenseStateMachine.VerifyToken(root.GetProperty("handler_token").GetString()!, keys);
        Assert.Equal("Handler Salon", handlerPayload.DisplayName);
        Assert.Equal(handlerPayload.IssuedAt.AddDays(14), handlerPayload.ValidUntil);
        var heartbeatPayload = LicenseStateMachine.VerifyToken(root.GetProperty("heartbeat_token").GetString()!, keys);
        Assert.Equal("Heartbeat Salon", heartbeatPayload.DisplayName);
        Assert.Equal(heartbeatPayload.IssuedAt.AddDays(14), heartbeatPayload.ValidUntil);
        var staffPayload = LicenseStateMachine.VerifyToken(root.GetProperty("staff_token").GetString()!, keys);
        Assert.Equal("Staff Login Salon", staffPayload.DisplayName);
        Assert.Equal(staffPayload.IssuedAt.AddDays(14), staffPayload.ValidUntil);

        var parts = token.Split('.');
        var fields = JsonSerializer.Deserialize<Dictionary<string, object?>>(Base64Url(parts[0]))!;
        fields["plan"] = "tampered";
        var tampered = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(fields))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + parts[1];
        Assert.Throws<InvalidLicenseTokenException>(() => LicenseStateMachine.VerifyToken(tampered, keys));
        fields["kid"] = "wrong-kid";
        var wrongKid = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(fields))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + parts[1];
        Assert.Throws<InvalidLicenseTokenException>(() => LicenseStateMachine.VerifyToken(wrongKid, keys));
    }

    private static byte[] Base64Url(string value) => Convert.FromBase64String(
        value.Replace('-', '+').Replace('_', '/') + new string('=', (4 - value.Length % 4) % 4));
}
