using System.Security.Cryptography;
using System.Text.Json;
using Elblik.Cli.Storage;
using Elblik.Core;
using Microsoft.EntityFrameworkCore;

namespace Elblik.Cli.Auth;

internal sealed class AuthenticationRequiredException(string message) : Exception(message);

internal sealed record AuthStatus(
    string Source,
    string State,
    DateTimeOffset? AccessReuseUntil,
    DateTimeOffset? RefreshExpiresAt,
    string ExpiryBasis = "unknown"
);

internal sealed class LocalAuth(
    ElblikAuthClient client,
    LocalStore store,
    TokenKeys keys,
    Func<string, string?> environment,
    TimeProvider clock
) : IElblikTokenProvider
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private AccessToken? _environmentToken;

    private (string? Access, string? Refresh) EnvironmentTokens()
    {
        var access = environment("ELBLIK_ACCESS_TOKEN");
        var refresh = environment("ELBLIK_REFRESH_TOKEN");
        if (access is not null && refresh is not null)
            throw new ArgumentException(
                "ELBLIK_ACCESS_TOKEN and ELBLIK_REFRESH_TOKEN cannot both be set."
            );
        return (access, refresh);
    }

    public async ValueTask<string> GetAccessTokenAsync(
        CancellationToken cancellationToken = default
    )
    {
        var (access, refresh) = EnvironmentTokens();
        if (access is not null)
            return access;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (refresh is not null)
            {
                if (
                    _environmentToken is null
                    || _environmentToken.ReuseUntil <= clock.GetUtcNow().AddMinutes(2)
                )
                    _environmentToken = await client.ExchangeAsync(refresh, cancellationToken);
                return _environmentToken.Value;
            }
            return await StoredTokenAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string> StoredTokenAsync(CancellationToken ct)
    {
        await using var stateLock = await store.LockAsync(ct);
        await using var db = await store.OpenAsync(ct);
        var row = await db.Credentials.SingleOrDefaultAsync(ct)
            ?? throw new AuthenticationRequiredException(
                "Run elblik auth set-token or set ELBLIK_ACCESS_TOKEN / ELBLIK_REFRESH_TOKEN."
            );
        var key = keys.Load(IsExternal(row));
        try
        {
            var payload = Decrypt(row, key);
            if (row.AccessReuseUntil > clock.GetUtcNow().AddMinutes(2))
                return payload.AccessToken;
            var token = await client.ExchangeAsync(payload.RefreshToken, ct);
            row.Payload = TokenCipher.Encrypt(payload with { AccessToken = token.Value }, key);
            row.AccessReuseUntil = token.ReuseUntil;
            await db.SaveChangesAsync(ct);
            return token.Value;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal void RequirePersistentSetup()
    {
        var mode = EnvironmentTokens();
        if (mode.Access is not null || mode.Refresh is not null)
            throw new AuthenticationRequiredException(
                "Unset ELBLIK_ACCESS_TOKEN and ELBLIK_REFRESH_TOKEN before persistent setup."
            );
    }

    internal async Task SetAsync(string refresh, CancellationToken ct)
    {
        RequirePersistentSetup();
        // Validate first; never destroy working credentials on a rejected replacement.
        var token = await client.ExchangeAsync(refresh, ct);
        await using var stateLock = await store.LockAsync(ct);
        await using var db = await store.OpenAsync(ct);
        var row = await db.Credentials.SingleOrDefaultAsync(ct);
        var external = row is null ? keys.UsesExternalKey : IsExternal(row);
        var key = keys.Load(external, create: row is null);
        try
        {
            var payload = TokenCipher.Encrypt(new(refresh, token.Value), key);
            if (row is null)
            {
                row = new();
                db.Credentials.Add(row);
            }
            row.Payload = payload;
            row.KeyProvider = external ? "external-v1" : "os-v1";
            row.AccessReuseUntil = token.ReuseUntil;
            row.RefreshExpiresAt = null;
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal async Task<AuthStatus> StatusAsync(CancellationToken ct)
    {
        var (access, refresh) = EnvironmentTokens();
        if (access is not null)
            return new("environment_access", "caller_managed", null, null);
        if (refresh is not null)
            return new("environment_refresh", "exchange_on_use", null, null);
        await using var stateLock = await store.LockAsync(ct);
        await using var db = await store.OpenAsync(ct);
        var row = await db.Credentials.SingleOrDefaultAsync(ct);
        return row is null
            ? new("local", "not_configured", null, null)
            : new(
                "local",
                row.AccessReuseUntil > clock.GetUtcNow().AddMinutes(2)
                    ? "cached"
                    : "renewal_required",
                row.AccessReuseUntil,
                row.RefreshExpiresAt,
                "conservative_23h_reuse_deadline_not_actual_expiry"
            );
    }

    internal async Task LogoutAsync(CancellationToken ct)
    {
        await using var stateLock = await store.LockAsync(ct);
        await using var db = await store.OpenAsync(ct);
        var row = await db.Credentials.SingleOrDefaultAsync(ct);
        if (row is null)
            return;
        // On deletion failure keep the row so logout can be retried.
        if (!IsExternal(row))
            TokenKeys.DeleteNative();
        db.Credentials.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    private static bool IsExternal(Credential row) =>
        row.KeyProvider switch
        {
            "external-v1" => true,
            "os-v1" => false,
            _ => throw new AuthenticationRequiredException("Unsupported credential key provider."),
        };

    private static TokenPayload Decrypt(Credential row, byte[] key)
    {
        try
        {
            return TokenCipher.Decrypt(row.Payload, key);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            throw new AuthenticationRequiredException(
                "Credentials could not be decrypted. Supply the original encryption key or replace the portal token."
            );
        }
    }
}
