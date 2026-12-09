using System.Security.Cryptography;
using System.Text.Json;
using Salon.Data;

namespace Salon.Services.Activation;

public sealed class ActivationException() : InvalidOperationException("Activation failed. Check the code and try again.");

public sealed record ActivationState(string SalonUrl, string AnonKey, string DisplayName, string? LogoUrl,
    Dictionary<string, bool> Features, string Token, string DeviceId, string SalonId = "",
    bool MaxSeenInitialized = false)
{
    public override string ToString() => $"ActivationState {{ DeviceId = {DeviceId} }}";
}

public interface IActivationStore
{
    ValueTask SaveAsync(ActivationState state, CancellationToken cancellationToken);
    ValueTask<ActivationState?> LoadAsync(CancellationToken cancellationToken);
}

public sealed class DpapiActivationStore(string path, ILocalKeyProtector protector) : IActivationStore
{
    public async ValueTask SaveAsync(ActivationState state, CancellationToken cancellationToken)
    {
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(state);
        string? temp = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var protectedBytes = protector.Protect(plaintext);
            temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await stream.WriteAsync(protectedBytes, cancellationToken);
                stream.Flush(true);
            }
            File.Move(temp, path, true);
            temp = null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            if (temp is not null) File.Delete(temp);
        }
    }

    public async ValueTask<ActivationState?> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return null;
        byte[]? plaintext = null;
        try
        {
            plaintext = protector.Unprotect(await File.ReadAllBytesAsync(path, cancellationToken));
            var state = JsonSerializer.Deserialize<ActivationState>(plaintext);
            if (state is null || string.IsNullOrWhiteSpace(state.SalonUrl) || string.IsNullOrWhiteSpace(state.AnonKey) ||
                string.IsNullOrWhiteSpace(state.DisplayName) || string.IsNullOrWhiteSpace(state.Token) ||
                !Guid.TryParse(state.DeviceId, out _) || state.Features is null) throw new ActivationException();
            return state;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (ActivationException) { throw; }
        catch { throw new ActivationException(); }
        finally { if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext); }
    }
}
