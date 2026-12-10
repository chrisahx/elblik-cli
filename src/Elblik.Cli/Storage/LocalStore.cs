using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Elblik.Cli.Storage;

internal sealed class LocalStore(string directory)
{
    internal string DirectoryPath { get; } = Path.GetFullPath(directory);
    private string DatabasePath => Path.Combine(DirectoryPath, "elblik.db");

    internal async Task<FileStream> LockAsync(CancellationToken ct)
    {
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
        using (PrivateFiles.Open(DatabasePath, FileShare.ReadWrite)) { }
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
