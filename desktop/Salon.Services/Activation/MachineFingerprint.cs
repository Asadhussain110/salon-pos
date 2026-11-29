using System.Security.Cryptography;
using System.Text;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Salon.Services.Activation;

public interface IMachineIdentifierSource { string ReadRawIdentifier(); }

public static class MachineFingerprint
{
    public static string Compute(IMachineIdentifierSource source)
    {
        var raw = source.ReadRawIdentifier();
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 256) throw new ActivationException();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            "SalonPOS-machine-fingerprint-v1\0" + raw))).ToLowerInvariant();
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsMachineIdentifierSource : IMachineIdentifierSource
{
    public string ReadRawIdentifier() => Registry.GetValue(
        @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Cryptography", "MachineGuid", null) as string
        ?? throw new ActivationException();
}
