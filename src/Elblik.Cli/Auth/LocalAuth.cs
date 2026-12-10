using System.Security.Cryptography;
using System.Text.Json;
using Elblik.Cli.Storage;
using Elblik.Core;
using Microsoft.EntityFrameworkCore;

namespace Elblik.Cli.Auth;

internal sealed class AuthenticationRequiredException(string message) : Exception(message);

internal sealed class KeyCleanupPendingException()
    : Exception(
        "Local credentials removed, but key cleanup is pending. Restore access to the original key location or unlock the vault, then retry auth logout. Persistent setup is blocked until cleanup succeeds. No remote revocation or secure erasure is implied."
    );

internal sealed record AuthStatus(
    string Source,
    string State,
    DateTimeOffset? AccessReuseUntil,
    DateTimeOffset? RefreshExpiresAt,
    string ExpiryBasis = "unknown",
    string? KeyProvider = null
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
        var key = keys.Load(row, store);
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

    internal async Task<bool> SetAsync(string refresh, CancellationToken ct)
    {
        RequirePersistentSetup();
        await using var stateLock = await store.LockAsync(ct);
        await using var db = await store.OpenAsync(ct);
        if (await db.PendingKeyCleanups.AnyAsync(ct))
            throw new KeyCleanupPendingException();
        var row = await db.Credentials.SingleOrDefaultAsync(ct);
        var selected = row is null
            ? keys.Select(store)
            : new SelectedKey(row.KeyProvider, row.FileConfigRoot, keys.Load(row, store));
        var key = selected.Bytes;
        try
        {
            // Validate the existing ciphertext before any remote call or replacement.
            if (row is not null)
                _ = Decrypt(row, key);
            var token = await ExchangeForSetupAsync(refresh, selected, ct);
            var firstFileLogin = row is null && selected.Provider == TokenKeys.FileProvider;
            var payload = TokenCipher.Encrypt(new(refresh, token.Value), key);
            if (row is null)
            {
                row = new();
                db.Credentials.Add(row);
            }
            row.Payload = payload;
            row.KeyProvider = selected.Provider;
            row.FileConfigRoot = selected.ConfigRoot;
            row.AccessReuseUntil = token.ReuseUntil;
            row.RefreshExpiresAt = null;
            await db.SaveChangesAsync(ct);
            return firstFileLogin;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private async Task<AccessToken> ExchangeForSetupAsync(
        string refresh,
        SelectedKey selected,
        CancellationToken ct
    )
    {
        try
        {
            return await client.ExchangeAsync(refresh, ct);
        }
        catch
        {
            // No save has been attempted, and the state lock is still held.
            if (selected.CreatedFile)
            {
                try
                {
                    FileKeys.Delete(selected.ConfigRoot!, store.StoreId);
                }
                catch (Exception)
                { /* A safe orphan can be reused by the next attempt. */
                }
            }
            throw;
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
                "conservative_23h_reuse_deadline_not_actual_expiry",
                row.KeyProvider
            );
    }

    internal async Task LogoutAsync(CancellationToken ct)
    {
        await using var stateLock = await store.LockAsync(ct);
        await using var db = await store.OpenAsync(ct);
        var row = await db.Credentials.SingleOrDefaultAsync(ct);
        var cleanup = await db.PendingKeyCleanups.SingleOrDefaultAsync(ct);
        if (row is not null)
        {
            if (cleanup is not null)
                throw new KeyCleanupPendingException();
            if (TokenKeys.Owned(row.KeyProvider))
            {
                cleanup = new PendingKeyCleanup
                {
                    KeyProvider = row.KeyProvider,
                    FileConfigRoot = row.FileConfigRoot,
                };
                db.PendingKeyCleanups.Add(cleanup);
            }
            db.Credentials.Remove(row);
            // EF commits removal and the nonsecret marker in one transaction.
            await db.SaveChangesAsync(ct);
        }
        if (cleanup is not null)
            await CompleteCleanupAsync(db, cleanup, ct);
    }

    private async Task CompleteCleanupAsync(
        LocalDatabase db,
        PendingKeyCleanup cleanup,
        CancellationToken ct
    )
    {
        try
        {
            keys.Delete(cleanup, store);
            db.PendingKeyCleanups.Remove(cleanup);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception)
        {
            // Even cancellation here is after commit: report removal, not a rollback.
            throw new KeyCleanupPendingException();
        }
    }

    private static TokenPayload Decrypt(Credential row, byte[] key)
    {
        try
        {
            return TokenCipher.Decrypt(row.Payload, key);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            throw new AuthenticationRequiredException(
                "Credentials could not be decrypted. Restore the original encryption key, or deliberately run auth logout before reconfiguring with a valid portal token."
            );
        }
    }
}
