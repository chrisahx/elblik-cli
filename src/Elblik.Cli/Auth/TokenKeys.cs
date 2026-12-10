using System.Security.Cryptography;
using Elblik.Cli.Storage;
using Latchkey;

namespace Elblik.Cli.Auth;

internal interface INativeKeys
{
    byte[]? Get(string name);
    void Set(string name, byte[] key);
    void Delete(string name);
}

internal sealed class NativeKeys : INativeKeys
{
    private static ILatchkey Store() => LatchkeyFactory.Create("com.github.chrisahx.elblik-cli");

    public byte[]? Get(string name) => Store().GetBytes(name);

    public void Set(string name, byte[] key) => Store().Set(name, key);

    public void Delete(string name) => Store().Delete(name);
}

internal sealed record SelectedKey(
    string Provider,
    string? ConfigRoot,
    byte[] Bytes,
    bool CreatedFile = false
);

internal sealed class TokenKeys(Func<string, string?> environment, INativeKeys? native = null)
{
    internal const string Legacy = "os-v1";
    internal const string Native = "os-v2";
    internal const string External = "external-v1";
    internal const string FileProvider = "file-v1";
    private readonly INativeKeys _native = native ?? new NativeKeys();

    private static string Slot(LocalStore store) => "token-encryption-v2-" + store.StoreId;

    internal SelectedKey Select(LocalStore store)
    {
        if (environment("ELBLIK_ENCRYPTION_KEY") is not null)
            return new(External, null, ExternalKey());
        var key = TryNative(store);
        if (key is not null)
            return new(Native, null, key);
        var root = FileKeys.ConfigRoot(environment);
        FileKeys.RequireSeparateLocation(root, store.DirectoryPath);
        var bytes = FileKeys.LoadOrCreate(root, store.StoreId, out var created);
        return new(FileProvider, root, bytes, created);
    }

    private byte[]? TryNative(LocalStore store)
    {
        try
        {
            var key = _native.Get(Slot(store));
            // Never replace an unusable vault entry.
            return key is not null ? ValidKey(key) : CreateNative(store);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private byte[]? CreateNative(LocalStore store)
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var accepted = false;
        try
        {
            _native.Set(Slot(store), key);
            accepted = NativeMatches(store, key);
            return accepted ? key : null;
        }
        finally
        {
            if (!accepted)
                CryptographicOperations.ZeroMemory(key);
        }
    }

    private bool NativeMatches(LocalStore store, byte[] key)
    {
        var persisted = _native.Get(Slot(store));
        if (persisted is null)
            return false;
        try
        {
            return CryptographicOperations.FixedTimeEquals(key, persisted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(persisted);
        }
    }

    private static byte[]? ValidKey(byte[]? key)
    {
        if (key?.Length == 32)
            return key;
        if (key is not null)
            CryptographicOperations.ZeroMemory(key);
        return null;
    }

    private byte[]? ReadProvider(Credential row, LocalStore store) =>
        row.KeyProvider switch
        {
            External => ExternalKey(),
            Legacy => _native.Get("token-encryption-v1"),
            Native => _native.Get(Slot(store)),
            FileProvider => FileKeys.Load(RequireRoot(row.FileConfigRoot), store.StoreId),
            _ => throw Unavailable(),
        };

    internal byte[] Load(Credential row, LocalStore store)
    {
        try
        {
            return ValidKey(ReadProvider(row, store)) ?? throw Unavailable();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Unavailable();
        }
    }

    internal static bool Owned(string provider) => provider is Native or FileProvider;

    internal void Delete(PendingKeyCleanup cleanup, LocalStore store)
    {
        switch (cleanup.KeyProvider)
        {
            case Native:
                _native.Delete(Slot(store));
                break;
            case FileProvider:
                FileKeys.Delete(RequireRoot(cleanup.FileConfigRoot), store.StoreId);
                break;
            default:
                throw Unavailable();
        }
    }

    private byte[] ExternalKey()
    {
        try
        {
            var bytes = Convert.FromBase64String(environment("ELBLIK_ENCRYPTION_KEY") ?? "");
            if (bytes.Length == 32)
                return bytes;
            CryptographicOperations.ZeroMemory(bytes);
        }
        catch (FormatException) { }
        throw new AuthenticationRequiredException(
            "ELBLIK_ENCRYPTION_KEY must be valid base64 encoding exactly 32 bytes. Restore the original key for existing credentials."
        );
    }

    private static string RequireRoot(string? root) => root ?? throw Unavailable();

    private static AuthenticationRequiredException Unavailable() =>
        new(
            "Encryption key unavailable or provider unsupported. Unlock the vault or restore the original key. Otherwise deliberately run auth logout, then auth set-token with a valid portal token. Existing credentials never fall back to another key."
        );
}
