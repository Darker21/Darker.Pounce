using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

public enum WatchStatus { Active, Paused, Stopped }

public class ProductWatch
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public required string Name { get; set; }
    public decimal TargetPrice { get; set; }
    public WatchStatus Status { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

public class Listing
{
    public Guid Id { get; set; }
    public required string Source { get; set; }
    public required string Shop { get; set; }
    public required string ExternalId { get; set; }
    public DateTimeOffset? LastCheckedAt { get; set; }
}

public class WatchListing
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public Guid ProductWatchId { get; set; }
    public Guid ListingId { get; set; }
    public int PackSize { get; set; } = 1;
}

public class PricePoint
{
    public Guid Id { get; set; }
    public Guid ListingId { get; set; }
    public DateTimeOffset CheckedAt { get; set; }
    public decimal Price { get; set; }
    public decimal? Delivery { get; set; }
    public bool InStock { get; set; }
    public required string Condition { get; set; }
}

public class BudgetUsage
{
    public required string Scope { get; set; }
    public DateOnly Month { get; set; }
    public decimal LimitGbp { get; set; }
    public decimal SpentGbp { get; set; }
}

public abstract partial class SpikeContext(DbContextOptions options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<ProductWatch>().Property(x => x.TargetPrice).HasPrecision(12, 2);
        b.Entity<Listing>().HasIndex(x => new { x.Source, x.Shop, x.ExternalId }).IsUnique();
        b.Entity<WatchListing>(e =>
        {
            e.HasIndex(x => new { x.OwnerId, x.ListingId }).IsUnique();
            e.HasOne<ProductWatch>().WithMany().HasForeignKey(x => x.ProductWatchId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Listing>().WithMany().HasForeignKey(x => x.ListingId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.PackSize).HasDefaultValue(1);
        });
        b.Entity<PricePoint>(e =>
        {
            e.Property(x => x.Price).HasPrecision(12, 2);
            e.Property(x => x.Delivery).HasPrecision(12, 2);
            e.HasOne<Listing>().WithMany().HasForeignKey(x => x.ListingId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.ListingId, x.CheckedAt });
        });
        b.Entity<BudgetUsage>(e =>
        {
            e.HasKey(x => new { x.Scope, x.Month });
            e.Property(x => x.LimitGbp).HasPrecision(12, 4);
            e.Property(x => x.SpentGbp).HasPrecision(12, 4);
        });
        foreach (var entity in b.Model.GetEntityTypes())
        {
            entity.SetTableName(Snake(entity.ClrType.Name));
            foreach (var p in entity.GetProperties()) p.SetColumnName(Snake(p.Name));
        }
    }

    private static string Snake(string s) => WordStart().Replace(s, "_").ToLowerInvariant();

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])")]
    private static partial Regex WordStart();
}

// One context per database, because each needs its own migrations.
public class PostgresContext(DbContextOptions<PostgresContext> options) : SpikeContext(options);
public class DsqlContext(DbContextOptions<DsqlContext> options) : SpikeContext(options);
