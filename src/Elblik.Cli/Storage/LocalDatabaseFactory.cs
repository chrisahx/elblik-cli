using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Elblik.Cli.Storage;

internal sealed class LocalDatabaseFactory : IDesignTimeDbContextFactory<LocalDatabase>
{
    public LocalDatabase CreateDbContext(string[] args) =>
        new(
            new DbContextOptionsBuilder<LocalDatabase>()
                .UseSqlite("Data Source=design-only.db")
                .Options
        );
}
