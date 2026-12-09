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
    ValueTask<bool> HasBeenInitializedAsync(CancellationToken cancellationToken);
}

/// <summary>
/// First activation calls InitializeAsync and writes a separate initialization marker.
/// Missing data thereafter fails closed: the marker distinguishes a store that was
/// deleted after first use from one that was never initialized (safe first-run repair).
/// </summary>
public sealed class DpapiMaxSeenUtcStore(string path, ILocalKeyProtector protector) : IMaxSeenUtcStore
{
    private string MarkerPath => path + ".initialized";

    public async ValueTask InitializeAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            using var gate = await AcquireAsync(cancellationToken);
            if (File.Exists(path)) { await ReadAsync(cancellationToken); WriteMarker(); return; }
            await WriteAsync(now, cancellationToken);
            WriteMarker();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (ClockStateException) { throw; }
        catch { throw new ClockStateException(); }
    }

    public ValueTask<bool> HasBeenInitializedAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(File.Exists(MarkerPath));

    private void WriteMarker()
    {
        try { File.WriteAllText(MarkerPath, "1"); }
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
            DateTimeOffset maximum;
            try
            {
                maximum = await maxSeen.ObserveAsync(now, cancellationToken);
                if (!activation.MaxSeenInitialized)
                {
                    // First successful evaluation after activation: record that the
                    // max_seen baseline exists so later deletion fails closed.
                    activation = activation with { MaxSeenInitialized = true };
                    await activations.SaveAsync(activation, cancellationToken);
                }
            }
            catch (ClockStateException) when (!activation.MaxSeenInitialized)
            {
                // Safe repair only for a store that was never initialized (for example
                // a crash between saving activation and initializing max_seen). A store
                // deleted after first use has the marker and still fails closed.
                if (await maxSeen.HasBeenInitializedAsync(cancellationToken)) throw;
                await maxSeen.InitializeAsync(now, cancellationToken);
                activation = activation with { MaxSeenInitialized = true };
                await activations.SaveAsync(activation, cancellationToken);
                maximum = await maxSeen.ObserveAsync(now, cancellationToken);
            }
            return LicenseStateMachine.Compute(new LicenseStateContext(now, activation.Token, publicKeysByKid,
                null, previousEffectiveState, hasOpenBill, isIdle, maximum));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (LicenseStateException) { throw; }
        catch { throw new LicenseStateException(); }
    }
}
