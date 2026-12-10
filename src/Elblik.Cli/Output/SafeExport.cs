using Elblik.Cli.Storage;

namespace Elblik.Cli.Output;

internal static class SafeExport
{
    internal static async Task WriteAsync(string path, byte[] content, CancellationToken ct)
    {
        var target = Path.GetFullPath(path);
        if (Path.Exists(target))
            throw new IOException("Target already exists.");
        var temp = Path.Combine(Path.GetDirectoryName(target)!, $".elblik-{Guid.NewGuid():N}.tmp");
        try
        {
            // CreateNew avoids overwriting or following an existing link.
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var stream = new FileStream(temp, options))
            {
                if (OperatingSystem.IsWindows())
                    PrivateFiles.RestrictFile(stream);
                await stream.WriteAsync(content, ct);
                await stream.FlushAsync(ct);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, target, overwrite: false);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}
