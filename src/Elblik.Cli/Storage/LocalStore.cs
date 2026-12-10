using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Elblik.Cli.Storage;

internal sealed class LocalStore(string directory)
{
    private readonly Lazy<string> _directory = new(() => StoreIdentity.CanonicalPath(directory));
    internal string DirectoryPath => _directory.Value;
    internal string DatabasePath => Path.Combine(DirectoryPath, "elblik.db");
    internal string StoreId => StoreIdentity.Id(StoreIdentity.CanonicalPath(DatabasePath));

    internal async Task<FileStream> LockAsync(CancellationToken ct)
    {
        StoreIdentity.RejectAliases(DatabasePath);
        PrivateFiles.PrepareDirectory(DirectoryPath);
        var wait = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return PrivateFiles.Open(Path.Combine(DirectoryPath, "state.lock"), FileShare.None);
            }
            catch (IOException) when (wait.Elapsed < TimeSpan.FromSeconds(20))
            {
                await Task.Delay(100, ct);
            }
        }
    }

    // Always hold the cross-process lock when opening/migrating or replacing credentials.
    internal async Task<LocalDatabase> OpenAsync(CancellationToken ct)
    {
        using (var file = PrivateFiles.Open(DatabasePath, FileShare.ReadWrite))
            PrivateKeyTree.ValidateSingleLink(file.SafeFileHandle);
        var connection = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Pooling = false,
            DefaultTimeout = 5,
        };
        var db = new LocalDatabase(
            new DbContextOptionsBuilder<LocalDatabase>().UseSqlite(connection.ToString()).Options
        );
        try
        {
            await db.Database.MigrateAsync(ct);
            return db;
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    internal static string DefaultDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "elblik"
        );
}
