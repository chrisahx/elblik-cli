using System.Security.Cryptography;
using System.Text;
using Elblik.Cli.Auth;
using Elblik.Cli.Storage;
using Elblik.Core;
using Microsoft.EntityFrameworkCore;

namespace Elblik.Tests.Cli;

public sealed class AuthTests
{
    [Fact]
    public void CipherIsRandomizedAuthenticatedAndVersioned()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var tokens = new TokenPayload("refresh-secret", "access-secret");
        var first = TokenCipher.Encrypt(tokens, key);
        var second = TokenCipher.Encrypt(tokens, key);
        Assert.NotEqual(first, second);
        Assert.DoesNotContain("secret", Encoding.UTF8.GetString(first));
        Assert.Equal(tokens, TokenCipher.Decrypt(first, key));
        Assert.ThrowsAny<CryptographicException>(() =>
            TokenCipher.Decrypt(first, RandomNumberGenerator.GetBytes(32))
        );
        first[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => TokenCipher.Decrypt(first, key));
        first[0] = 9;
        Assert.ThrowsAny<CryptographicException>(() => TokenCipher.Decrypt(first, key));
    }

    [Fact]
    public async Task MigrationsAndReplacementPreserveEncryptedCredentialsOnFailure()
    {
        using var temp = new TempDirectory();
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        string? Env(string name) => name == "ELBLIK_ENCRYPTION_KEY" ? key : null;
        using var handler = new FakeHandler(
            (r, ct) =>
                Task.FromResult(
                    r.Headers.Authorization!.Parameter == "invalid"
                        ? FakeHandler.Json("secret", System.Net.HttpStatusCode.Unauthorized)
                        : FakeHandler.Json("""{"result":"access-secret"}""")
                )
        );
        using var http = new HttpClient(handler);
        var store = new LocalStore(temp.Path);
        var auth = new LocalAuth(
            new(http, new FixedClock()),
            store,
            new(Env),
            Env,
            new FixedClock()
        );
        await auth.SetAsync("refresh-secret", default);
        await Assert.ThrowsAsync<ElblikApiException>(() => auth.SetAsync("invalid", default));
        Assert.Equal("access-secret", await auth.GetAccessTokenAsync());
        Assert.Equal("cached", (await auth.StatusAsync(default)).State);
        Assert.Equal(2, handler.Calls); // no fetch for status or cached access
        var bytes = await File.ReadAllBytesAsync(System.IO.Path.Combine(temp.Path, "elblik.db"));
        Assert.DoesNotContain("refresh-secret", Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain("access-secret", Encoding.UTF8.GetString(bytes));
        await auth.LogoutAsync(default);
        Assert.Equal("not_configured", (await auth.StatusAsync(default)).State);
    }

    [Fact]
    public async Task StatelessRefreshIsReusedWithoutCreatingStorage()
    {
        using var temp = new TempDirectory();
        string? Env(string name) => name == "ELBLIK_REFRESH_TOKEN" ? "refresh" : null;
        using var handler = new FakeHandler(
            (r, ct) => Task.FromResult(FakeHandler.Json("""{"result":"access"}"""))
        );
        using var http = new HttpClient(handler);
        var auth = new LocalAuth(
            new(http, new FixedClock()),
            new(temp.Path),
            new(Env),
            Env,
            new FixedClock()
        );
        var requests = Enumerable.Range(0, 5).Select(async _ => await auth.GetAccessTokenAsync());
        Assert.All(await Task.WhenAll(requests), value => Assert.Equal("access", value));
        Assert.Equal(1, handler.Calls);
        Assert.Equal("environment_refresh", (await auth.StatusAsync(default)).Source);
        Assert.False(Directory.Exists(temp.Path));
        await Assert.ThrowsAsync<AuthenticationRequiredException>(() =>
            auth.SetAsync("refresh", default)
        );
    }

    [Fact]
    public async Task SimultaneousEnvironmentTokensAreRejected()
    {
        using var temp = new TempDirectory();
        string? Env(string name) => "value";
        using var http = new HttpClient();
        var auth = new LocalAuth(new(http), new(temp.Path), new(Env), Env, new FixedClock());
        await Assert.ThrowsAsync<ArgumentException>(() => auth.GetAccessTokenAsync().AsTask());
        Assert.False(Directory.Exists(temp.Path));
    }

    [Fact]
    public async Task ConcurrentStoredRenewalsReloadAfterTheCrossProcessLock()
    {
        using var temp = new TempDirectory();
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        string? Env(string name) => name == "ELBLIK_ENCRYPTION_KEY" ? key : null;
        using var handler = new FakeHandler(
            async (r, ct) =>
            {
                await Task.Delay(20, ct);
                return FakeHandler.Json("""{"result":"access"}""");
            }
        );
        using var http = new HttpClient(handler);
        var store = new LocalStore(temp.Path);
        LocalAuth Create() =>
            new(new(http, new FixedClock()), store, new(Env), Env, new FixedClock());
        await Create().SetAsync("refresh", default);
        await using (var stateLock = await store.LockAsync(default))
        await using (var db = await store.OpenAsync(default))
        {
            (await db.Credentials.SingleAsync()).AccessReuseUntil = new FixedClock()
                .GetUtcNow()
                .AddHours(-1);
            await db.SaveChangesAsync();
        }
        await Task.WhenAll(
            Create().GetAccessTokenAsync().AsTask(),
            Create().GetAccessTokenAsync().AsTask()
        );
        Assert.Equal(2, handler.Calls); // setup + exactly one renewal
    }
}
