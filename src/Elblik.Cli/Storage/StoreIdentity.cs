using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Elblik.Cli.Storage;

internal static class StoreIdentity
{
    internal static string CanonicalPath(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        RejectAliases(full);
        if (OperatingSystem.IsWindows())
        {
            RejectWindowsCaseSensitive(full);
            full = full.ToUpperInvariant();
        }
        else if (OperatingSystem.IsMacOS())
        {
            if (!MacCaseSensitive(full))
                full = full.ToUpperInvariant();
        }
        return full;
    }

    private static bool MacCaseSensitive(string path)
    {
        var existing = path;
        while (!Path.Exists(existing))
            existing = Path.GetDirectoryName(existing)
                ?? throw new IOException("Cannot determine filesystem case rules.");
        var sensitive = PathConf(existing, 11); // Darwin _PC_CASE_SENSITIVE
        if (sensitive < 0)
            throw new IOException("Cannot determine filesystem case rules.");
        return sensitive != 0;
    }

    internal static void RejectAliases(string path)
    {
        for (var current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            var info = new FileInfo(current);
            if (
                info.LinkTarget is not null
                || (
                    Path.Exists(current)
                    && File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)
                )
            )
                throw new IOException(
                    "Linked/reparse paths cannot identify an Elblik store or key location. Use its original absolute path."
                );
        }
    }

    private static void RejectWindowsAliases(string path)
    {
        if (
            path.StartsWith("\\\\?\\", StringComparison.Ordinal)
            || path.Contains('~')
            || path.Split(Path.DirectorySeparatorChar)
                .Any(part => part.EndsWith('.') || part.EndsWith(' '))
        )
            throw new IOException(
                "Device, short-name and trailing-dot/space path aliases cannot identify an Elblik store."
            );
    }

    private static void RejectWindowsCaseSensitive(string path)
    {
        RejectWindowsAliases(path);
        for (
            var current = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            current is not null;
            current = Path.GetDirectoryName(current)
        )
        {
            if (!Directory.Exists(current))
                continue;
            CheckWindowsDirectoryCase(current);
        }
    }

    private static void CheckWindowsDirectoryCase(string path)
    {
        using var handle = CreateFile(path, 0x80, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new IOException("Cannot identify the store directory.");
        if (!GetFileInformationByHandleEx(handle, 23, out var flags, 4))
            throw new IOException("Cannot determine filesystem case rules.");
        if ((flags & 1) != 0)
            throw new IOException(
                "Case-sensitive Windows directories are not supported for local authentication."
            );
    }

    [DllImport("libc", EntryPoint = "pathconf", SetLastError = true)]
    private static extern long PathConf(string path, int name);

    [DllImport(
        "kernel32.dll",
        EntryPoint = "CreateFileW",
        CharSet = CharSet.Unicode,
        SetLastError = true
    )]
    private static extern SafeFileHandle CreateFile(
        string path,
        uint access,
        uint share,
        IntPtr security,
        uint creation,
        uint flags,
        IntPtr template
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle handle,
        int kind,
        out uint flags,
        uint size
    );

    internal static string Id(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
}
