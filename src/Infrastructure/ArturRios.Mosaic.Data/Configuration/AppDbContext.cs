using ArturRios.Data.Relational.Core.Configuration;
using ArturRios.Mosaic.Data.EntityMaps;
using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Data.Configuration;

/// <summary>
///     The server's database (System Requirements Document §4): PostgreSQL, with snake_case names
///     (Technology Stack Document §5). Each use case adds the entities it needs and their migration.
/// </summary>
/// <remarks>
///     Sensitive data logging and detailed errors are never turned on: the rows hold what NFR-10 forbids
///     logging, and a parameter value in a log line is a logged value.
/// </remarks>
public class AppDbContext(DbContextOptions options) : BaseDbContext(options)
{
    public DbSet<Account> Accounts { get; init; }

    public DbSet<Device> Devices { get; init; }

    public DbSet<DeviceSession> DeviceSessions { get; init; }

    public DbSet<PaddleNotification> PaddleNotifications { get; init; }

    public DbSet<VaultEnvelope> VaultEnvelopes { get; init; }

    public DbSet<ContentKey> ContentKeys { get; init; }

    public DbSet<DeviceKeyGrant> DeviceKeyGrants { get; init; }

    public DbSet<Pairing> Pairings { get; init; }

    public DbSet<PairingKey> PairingKeys { get; init; }

    public DbSet<PendingKeyReplacement> PendingKeyReplacements { get; init; }

    public DbSet<Item> Items { get; init; }

    public DbSet<Revision> Revisions { get; init; }

    public DbSet<FormerDevice> FormerDevices { get; init; }

    public DbSet<VaultMove> VaultMoves { get; init; }

    public DbSet<KeyReplacementClaim> KeyReplacementClaims { get; init; }

    public DbSet<Subscription> Subscriptions { get; init; }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.UseSnakeCaseNamingConvention();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>().Configure();
        modelBuilder.Entity<Device>().Configure();
        modelBuilder.Entity<DeviceSession>().Configure();
        modelBuilder.Entity<PaddleNotification>().Configure();
        modelBuilder.Entity<VaultEnvelope>().Configure();
        modelBuilder.Entity<ContentKey>().Configure();
        modelBuilder.Entity<DeviceKeyGrant>().Configure();
        modelBuilder.Entity<Pairing>().Configure();
        modelBuilder.Entity<PairingKey>().Configure();
        modelBuilder.Entity<PendingKeyReplacement>().Configure();
        modelBuilder.Entity<Item>().Configure();
        modelBuilder.Entity<Revision>().Configure();
        modelBuilder.Entity<FormerDevice>().Configure();
        modelBuilder.Entity<VaultMove>().Configure();
        modelBuilder.Entity<KeyReplacementClaim>().Configure();
        modelBuilder.Entity<Subscription>().Configure();
    }
}
