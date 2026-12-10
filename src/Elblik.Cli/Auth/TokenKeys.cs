using System.Security.Cryptography;
using Latchkey;

namespace Elblik.Cli.Auth;

internal sealed class TokenKeys(Func<string, string?> environment)
{
    private const string KeyName = "token-encryption-v1";
    internal bool UsesExternalKey => environment("ELBLIK_ENCRYPTION_KEY") is not null;

    private static ILatchkey OsStore() => LatchkeyFactory.Create("com.github.chrisahx.elblik-cli");

    internal byte[] Load(bool external, bool create = false)
    {
        try
        {
            var key = external ? External() : Native(create);
            if (key?.Length == 32)
                return key;
            if (key is not null)
                CryptographicOperations.ZeroMemory(key);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Unavailable();
        }
        throw Unavailable();
    }

    private byte[]? External() =>
        environment("ELBLIK_ENCRYPTION_KEY") is { } key ? Convert.FromBase64String(key) : null;

    private static byte[]? Native(bool create)
    {
        var store = OsStore();
        var key = store.GetBytes(KeyName);
        if (key is not null || !create)
            return key;
        key = RandomNumberGenerator.GetBytes(32);
        try
        {
            store.Set(KeyName, key);
            return key;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
    }

    internal static void DeleteNative()
    {
        try
        {
            OsStore().Delete(KeyName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new AuthenticationRequiredException(
                "Could not remove the OS key. Unlock the credential store and retry logout."
            );
        }
    }

    private static AuthenticationRequiredException Unavailable() =>
        new(
            "Encryption key unavailable. Unlock the OS credential store, provide the original ELBLIK_ENCRYPTION_KEY, or use stateless environment authentication."
        );
}
