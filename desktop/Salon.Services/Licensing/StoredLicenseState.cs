using System.Security.Cryptography;
using Salon.Core;
using Salon.Data;
using Salon.Services.Activation;

namespace Salon.Services.Licensing;

public sealed class ClockStateException() : InvalidOperationException("Clock state is unavailable. Fix the PC date/time or activate again.");
public sealed class LicenseStateException() : InvalidOperationException("License state is unavailable. Check activation and PC date/time.");

public interface IMaxSeenUtcStore
{
    ValueTask InitializeAsync(DateTimeOffset now, CancellationToken cancellationToken);
    ValueTask<DateTimeOffset> ObserveAsync(DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>Only first activation calls InitializeAsync; missing data thereafter fails closed.</summary>
public sealed class DpapiMaxSeenUtcStore(string path, ILocalKeyProtector protector) : IMaxSeenUtcStore
{
    public async ValueTask InitializeAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            using var gate = await AcquireAsync(cancellationToken);
            if (File.Exists(path)) { await ReadAsync(cancellationToken); return; }
            await WriteAsync(now, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (ClockStateException) { throw; }
        catch { throw new ClockStateException(); }
    }

    public async ValueTask<DateTimeOffset> ObserveAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            using var gate = await AcquireAsync(cancellationToken);
            var maximum = await ReadAsync(cancellationToken);
            if (now <= maximum) return maximum;
            await WriteAsync(now, cancellationToken);
            return now;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (ClockStateException) { throw; }
        catch { throw new ClockStateException(); }
    }

    private async Task<FileStream> AcquireAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var retries = 0;
        while (true)
        {
            try
            {
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.Asynchronous);
            }
            catch (IOException)
            {
                if (retries++ == 50) throw;
                await Task.Delay(20, cancellationToken);
            }
        }
    }

    private async Task<DateTimeOffset> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) throw new ClockStateException();
        byte[]? plaintext = null;
        try
        {
            plaintext = protector.Unprotect(await File.ReadAllBytesAsync(path, cancellationToken));
            if (plaintext.Length != 8) throw new ClockStateException();
            return new DateTimeOffset(BitConverter.ToInt64(plaintext), TimeSpan.Zero);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (ClockStateException) { throw; }
        catch { throw new ClockStateException(); }
        finally { if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext); }
    }

    private async Task WriteAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var plaintext = BitConverter.GetBytes(now.UtcDateTime.Ticks);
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
}

public interface IStoredLicenseStateProvider
{
    Task<LicenseStateResult> GetAsync(LicenseState? previousEffectiveState = null,
        bool hasOpenBill = false, bool isIdle = true, CancellationToken cancellationToken = default);
}

public sealed class StoredLicenseStateProvider(IActivationStore activations, IMaxSeenUtcStore maxSeen,
    IReadOnlyDictionary<string, byte[]> publicKeysByKid, TimeProvider clock) : IStoredLicenseStateProvider
{
    public async Task<LicenseStateResult> GetAsync(LicenseState? previousEffectiveState = null,
        bool hasOpenBill = false, bool isIdle = true, CancellationToken cancellationToken = default)
    {
        try
        {
            var activation = await activations.LoadAsync(cancellationToken) ?? throw new LicenseStateException();
            var now = clock.GetUtcNow();
            var maximum = await maxSeen.ObserveAsync(now, cancellationToken);
            return LicenseStateMachine.Compute(new LicenseStateContext(now, activation.Token, publicKeysByKid,
                null, previousEffectiveState, hasOpenBill, isIdle, maximum));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (LicenseStateException) { throw; }
        catch { throw new LicenseStateException(); }
    }
}
