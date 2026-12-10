using System.Security.Cryptography;

namespace Elblik.Cli.Storage;

internal static class FileKeys
{
    internal static string ConfigRoot(Func<string, string?> environment)
    {
        string? root;
        if (OperatingSystem.IsWindows())
            root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        else if (OperatingSystem.IsMacOS())
            root = Path.Combine(Home(), "Library", "Application Support");
        else
        {
            var xdg = environment("XDG_CONFIG_HOME");
            root =
                xdg is not null && Path.IsPathFullyQualified(xdg)
                    ? xdg
                    : Path.Combine(Home(), ".config");
        }
        return ValidateRoot(
            string.IsNullOrEmpty(root)
                ? root
                : Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))
        );
    }

    internal static void RequireSeparateLocation(string root, string dataDirectory)
    {
        var tree = StoreIdentity.CanonicalPath(
            Path.Combine(root, OperatingSystem.IsLinux() ? "elblik" : "elblik-cli", "keys")
        );
        var data = StoreIdentity.CanonicalPath(dataDirectory);
        if (Contains(tree, data) || Contains(data, tree))
            throw new KeyStorageException(
                "The key tree must be separate from the database directory. Choose a separate user configuration root or move the database."
            );
    }

    private static bool Contains(string parent, string child) =>
        parent == child
        || child.StartsWith(
            Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar,
            StringComparison.Ordinal
        );

    private static string Home()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Path.IsPathFullyQualified(home))
            throw new KeyStorageException(
                "Cannot determine an absolute user configuration location."
            );
        return home;
    }

    private static string ValidateRoot(string? root)
    {
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root))
            throw new KeyStorageException(
                "Cannot determine an absolute user configuration location."
            );
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!string.Equals(full, root, StringComparison.Ordinal))
            throw new KeyStorageException("The saved key configuration root is not canonical.");
        return full;
    }

    private static PrivateKeyTree Open(string root, bool create) =>
        new(ValidateRoot(root), OperatingSystem.IsLinux() ? "elblik" : "elblik-cli", create);

    internal static byte[] LoadOrCreate(string root, string id) => LoadOrCreate(root, id, out _);

    internal static byte[] LoadOrCreate(string root, string id, out bool created)
    {
        created = false;
        using var tree = Open(root, true);
        using var existing = tree.OpenKey(id, false);
        if (existing is not null)
            return Read(existing);
        var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            using var stream = tree.OpenKey(id, true)!;
            stream.Write(key);
            stream.Flush(true);
            created = true;
            return key;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
    }

    internal static byte[] Load(string root, string id)
    {
        using var tree = Open(root, false);
        using var stream = tree.OpenKey(id, false)
            ?? throw new KeyStorageException(
                "Original file key is missing. Restore it separately from the database, or deliberately log out and reconfigure."
            );
        return Read(stream);
    }

    private static byte[] Read(FileStream stream)
    {
        var key = new byte[32];
        try
        {
            if (stream.Length != 32)
                throw new KeyStorageException(
                    "Invalid orphan or saved file key. Restore the original key, or log out and explicitly remove the orphan before reconfiguring; it will not be overwritten."
                );
            stream.ReadExactly(key);
            return key;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
    }

    internal static void Delete(string root, string id)
    {
        try
        {
            using var tree = Open(root, false);
            tree.DeleteKey(id);
        }
        catch (DirectoryNotFoundException) { }
    }
}
