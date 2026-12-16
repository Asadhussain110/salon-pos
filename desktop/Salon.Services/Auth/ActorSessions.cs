using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Salon.Data;
using Salon.Sync;

namespace Salon.Services.Auth;

public sealed class ActorSessionException() : InvalidOperationException("Actor sign-in failed. Check credentials and try again.");
public enum RefreshSaveStep { Protect, Write, Flush, Rename }
public interface IRefreshSaveHook { void Before(RefreshSaveStep step); }

public interface IRefreshTokenStore
{
    ValueTask<string?> LoadAsync(Guid actorStaffId, CancellationToken cancellationToken);
    ValueTask SaveAsync(Guid actorStaffId, string refreshToken, CancellationToken cancellationToken);
}

/// <summary>R5-6: resolves the auth user linked to a staff row so a token cannot be paired with the wrong staff id.</summary>
public interface IStaffAuthBinding
{
    Guid? AuthUserIdFor(Guid staffId);
}

/// <summary>One PC-local DPAPI file per staff member; plaintext never reaches the durable file.</summary>
public sealed class DpapiRefreshTokenStore(string directory, ILocalKeyProtector protector, IRefreshSaveHook? hook = null) : IRefreshTokenStore
{
    public async ValueTask SaveAsync(Guid actorStaffId, string refreshToken, CancellationToken cancellationToken)
    {
        if (actorStaffId == Guid.Empty || string.IsNullOrWhiteSpace(refreshToken)) throw new ActorSessionException();
        hook?.Before(RefreshSaveStep.Protect);
        var plaintext = Encoding.UTF8.GetBytes(refreshToken); string? temp = null;
        try
        {
            var protectedBytes = protector.Protect(plaintext);
            Directory.CreateDirectory(directory); var path = Path(actorStaffId); temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            hook?.Before(RefreshSaveStep.Write);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await stream.WriteAsync(protectedBytes, cancellationToken);
                hook?.Before(RefreshSaveStep.Flush); stream.Flush(true);
            }
            hook?.Before(RefreshSaveStep.Rename); File.Move(temp, Path(actorStaffId), true); temp = null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            if (temp is not null) File.Delete(temp);
        }
    }

    public async ValueTask<string?> LoadAsync(Guid actorStaffId, CancellationToken cancellationToken)
    {
        if (actorStaffId == Guid.Empty) throw new ActorSessionException();
        if (!File.Exists(Path(actorStaffId))) return null;
        byte[]? plaintext = null;
        try
        {
            plaintext = protector.Unprotect(await File.ReadAllBytesAsync(Path(actorStaffId), cancellationToken));
            var token = Encoding.UTF8.GetString(plaintext);
            return string.IsNullOrWhiteSpace(token) ? throw new ActorSessionException() : token;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (ActorSessionException) { throw; }
        catch { throw new ActorSessionException(); }
        finally { if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext); }
    }

    private string Path(Guid actorStaffId) => System.IO.Path.Combine(directory, actorStaffId.ToString("N") + ".refresh");
}

/// <summary>D3 salon Auth sessions. Access tokens are process-memory only; no credential is logged.</summary>
public sealed class SalonAuthSessionProvider(HttpClient http, IRefreshTokenStore store, string anonKey,
    IStaffAuthBinding? binding = null, Uri? salonUrl = null) : IActorSessionProvider
{
    private readonly ConcurrentDictionary<Guid, ActorSession> _access = new();
    private readonly ConcurrentDictionary<Guid, Lazy<Task<ActorSession?>>> _refreshes = new();
    private readonly ConcurrentDictionary<Guid, byte> _passwordRequired = new();

    public async Task<ActorSession> SignInAsync(Guid actorStaffId, string email, string password, CancellationToken cancellationToken)
    {
        try
        {
            if (actorStaffId == Guid.Empty) throw new ActorSessionException();
            var tokens = await PasswordAsync(email, password, cancellationToken);
            return await StoreSignInAsync(actorStaffId, tokens, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (ActorSessionException) { throw; }
        catch { throw new ActorSessionException(); }
    }

    public async Task SignInForSetupAsync(string email, string password,
        Func<Guid, string, CancellationToken, Task<Guid>> prepare, CancellationToken cancellationToken)
    {
        try
        {
            var tokens = await PasswordAsync(email, password, cancellationToken);
            if (!TryGetSubject(tokens.AccessToken, out var subject)) throw new ActorSessionException();
            var actor = await prepare(subject, tokens.AccessToken, cancellationToken);
            await StoreSignInAsync(actor, tokens, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (ActorSessionException) { throw; }
        catch { throw new ActorSessionException(); }
    }

    private Task<AuthTokens> PasswordAsync(string email, string password, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 320 ||
            string.IsNullOrEmpty(password) || password.Length > 4096) throw new ActorSessionException();
        return ExchangeAsync("password", new { email, password }, cancellationToken);
    }

    private async Task<ActorSession> StoreSignInAsync(Guid actor, AuthTokens tokens, CancellationToken cancellationToken)
    {
        EnsureBound(actor, tokens.AccessToken);
        await store.SaveAsync(actor, tokens.RefreshToken, cancellationToken);
        var session = new ActorSession(actor, tokens.AccessToken);
        _access[actor] = session;
        _passwordRequired.TryRemove(actor, out _);
        return session;
    }

    public bool NeedsPasswordSignIn(Guid actorStaffId) => _passwordRequired.ContainsKey(actorStaffId);

    public async ValueTask<ActorSession?> GetSessionAsync(Guid actorStaffId, CancellationToken cancellationToken) =>
        _access.TryGetValue(actorStaffId, out var session) ? session : await RefreshSessionAsync(actorStaffId, cancellationToken);

    public async ValueTask<ActorSession?> RefreshSessionAsync(Guid actorStaffId, CancellationToken cancellationToken)
    {
        if (actorStaffId == Guid.Empty || _passwordRequired.ContainsKey(actorStaffId)) return null;
        var pending = _refreshes.GetOrAdd(actorStaffId, id => new Lazy<Task<ActorSession?>>(() => RefreshCoreAsync(id, cancellationToken),
            LazyThreadSafetyMode.ExecutionAndPublication));
        try { return await pending.Value; }
        finally { ((ICollection<KeyValuePair<Guid, Lazy<Task<ActorSession?>>>>)_refreshes).Remove(new(actorStaffId, pending)); }
    }

    private async Task<ActorSession?> RefreshCoreAsync(Guid actorStaffId, CancellationToken cancellationToken)
    {
        _access.TryRemove(actorStaffId, out _);
        try
        {
            var refreshToken = await store.LoadAsync(actorStaffId, cancellationToken);
            if (refreshToken is null) return null;
            var tokens = await ExchangeAsync("refresh_token", new { refresh_token = refreshToken }, cancellationToken);
            EnsureBound(actorStaffId, tokens.AccessToken);
            await store.SaveAsync(actorStaffId, tokens.RefreshToken, cancellationToken); // old file survives until this completes
            var session = new ActorSession(actorStaffId, tokens.AccessToken); _access[actorStaffId] = session;
            return session;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (ActorSessionException) { _passwordRequired[actorStaffId] = 0; return null; }
        catch { return null; }
    }

    /// <summary>
    /// R5-6: the token endpoint's subject is the Supabase auth user. Bind it to the
    /// staff row's auth_user_id before the session, refresh file or outbox actor can
    /// use the caller-supplied staff id. Missing binding, malformed JWT or mismatch
    /// fails closed.
    /// </summary>
    private void EnsureBound(Guid actorStaffId, string accessToken)
    {
        if (binding?.AuthUserIdFor(actorStaffId) is not { } expected ||
            !TryGetSubject(accessToken, out var subject) || subject != expected)
            throw new ActorSessionException();
    }

    private static bool TryGetSubject(string token, out Guid subject)
    {
        subject = default;
        var parts = token.Split('.');
        if (parts.Length != 3 || parts[1].Length is 0 or > 12288) return false;
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload += new string('=', (4 - payload.Length % 4) % 4);
            using var json = JsonDocument.Parse(Convert.FromBase64String(payload));
            return Guid.TryParse(json.RootElement.GetProperty("sub").GetString(), out subject) && subject != Guid.Empty;
        }
        catch { return false; }
    }

    private async Task<AuthTokens> ExchangeAsync(string grant, object payload, CancellationToken cancellationToken)
    {
        try
        {
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            var endpoint = new Uri("auth/v1/token?grant_type=" + grant, UriKind.Relative);
            using var request = new HttpRequestMessage(HttpMethod.Post, salonUrl is null ? endpoint : new Uri(salonUrl, endpoint)) { Content = content };
            request.Headers.Add("apikey", anonKey);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode is HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500) throw new HttpRequestException();
            if (!response.IsSuccessStatusCode) throw new ActorSessionException();
            if (response.Content.Headers.ContentLength > 65536) throw new ActorSessionException();
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            if (json.Length > 65536) throw new ActorSessionException();
            using var document = JsonDocument.Parse(json);
            var access = document.RootElement.GetProperty("access_token").GetString();
            var refresh = document.RootElement.GetProperty("refresh_token").GetString();
            if (string.IsNullOrWhiteSpace(access) || string.IsNullOrWhiteSpace(refresh) || access.Length > 16384 || refresh.Length > 16384)
                throw new ActorSessionException();
            return new AuthTokens(access, refresh);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (ActorSessionException) { throw; }
        catch (HttpRequestException) { throw; }
        catch { throw new ActorSessionException(); }
    }

    private sealed record AuthTokens(string AccessToken, string RefreshToken);
}
