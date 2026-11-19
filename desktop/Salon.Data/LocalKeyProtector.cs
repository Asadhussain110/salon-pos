using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Salon.Data;

/// <summary>Protects local database keys and secrets; production uses Windows DPAPI.</summary>
public interface ILocalKeyProtector
{
    byte[] Protect(byte[] plaintext);
    byte[] Unprotect(byte[] protectedBytes);
}

[SupportedOSPlatform("windows")]
public sealed class DpapiProtector : ILocalKeyProtector
{
    public byte[] Protect(byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        return ProtectedData.Protect(plaintext, optionalEntropy: null, DataProtectionScope.CurrentUser);
    }

    public byte[] Unprotect(byte[] protectedBytes)
    {
        ArgumentNullException.ThrowIfNull(protectedBytes);
        return ProtectedData.Unprotect(protectedBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
    }
}
