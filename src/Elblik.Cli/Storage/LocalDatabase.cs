using Microsoft.EntityFrameworkCore;

namespace Elblik.Cli.Storage;

internal sealed class LocalDatabase(DbContextOptions<LocalDatabase> options) : DbContext(options)
{
    internal DbSet<Credential> Credentials => Set<Credential>();
    internal DbSet<PendingKeyCleanup> PendingKeyCleanups => Set<PendingKeyCleanup>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PendingKeyCleanup>(entity =>
        {
            entity.ToTable("PendingKeyCleanups", table =>
                table.HasCheckConstraint("CK_single_cleanup", "Id = 1")
            );
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.KeyProvider).IsRequired();
        });
        modelBuilder.Entity<Credential>(entity =>
        {
            entity.ToTable("Credentials", table =>
                table.HasCheckConstraint("CK_single_credential", "Id = 1")
            );
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Payload).IsRequired();
            entity.Property(x => x.KeyProvider).IsRequired();
        });
    }
}

internal sealed class Credential
{
    public int Id { get; set; } = 1;
    public byte[] Payload { get; set; } = [];
    public string KeyProvider { get; set; } = "";
    public string? FileConfigRoot { get; set; }
    public DateTimeOffset? AccessReuseUntil { get; set; }
    public DateTimeOffset? RefreshExpiresAt { get; set; }
}

internal sealed class PendingKeyCleanup
{
    public int Id { get; set; } = 1;
    public string KeyProvider { get; set; } = "";
    public string? FileConfigRoot { get; set; }
}
