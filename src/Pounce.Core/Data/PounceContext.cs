using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace Pounce.Core.Data;

public abstract partial class PounceContext(DbContextOptions options) : DbContext(options)
{
    /// <summary>Not "public", because AWS only documents giving the app's user access to a schema of its own.</summary>
    public const string Schema = "pounce";

    public DbSet<Shop> Shops => Set<Shop>();
    public DbSet<Listing> Listings => Set<Listing>();
    public DbSet<PricePoint> PricePoints => Set<PricePoint>();
    public DbSet<SourceUsage> SourceUsage => Set<SourceUsage>();
    public DbSet<BudgetUsage> BudgetUsage => Set<BudgetUsage>();
    public DbSet<Budget> Budgets => Set<Budget>();
    public DbSet<BudgetChange> BudgetChanges => Set<BudgetChange>();
    public DbSet<User> Users => Set<User>();
    public DbSet<ProductWatch> ProductWatches => Set<ProductWatch>();
    public DbSet<WatchListing> WatchListings => Set<WatchListing>();
    public DbSet<WatchPause> WatchPauses => Set<WatchPause>();
    public DbSet<Alert> Alerts => Set<Alert>();
    public DbSet<WatchRequest> WatchRequests => Set<WatchRequest>();
    public DbSet<NotificationDestination> NotificationDestinations => Set<NotificationDestination>();
    public DbSet<WatchDestination> WatchDestinations => Set<WatchDestination>();
    public DbSet<NotificationDelivery> NotificationDeliveries => Set<NotificationDelivery>();
    public DbSet<NotificationBrowser> NotificationBrowsers => Set<NotificationBrowser>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<Shop>().HasIndex(shop => new { shop.Source, shop.ExternalId }).IsUnique();
        modelBuilder.Entity<SourceUsage>().HasKey(usage => new { usage.Source, usage.PeriodStart });
        modelBuilder.Entity<BudgetUsage>(usage =>
        {
            usage.HasKey(u => new { u.Scope, u.Month });
            // One request can cost less than a penny.
            usage.Property(u => u.SpentGbp).HasPrecision(12, 4);
        });
        modelBuilder.Entity<Budget>(budget =>
        {
            budget.HasKey(b => b.Scope);
            budget.Property(b => b.LimitGbp).HasPrecision(12, 2);
            budget.Property(b => b.PreviousLimitGbp).HasPrecision(12, 2);
        });
        modelBuilder.Entity<BudgetChange>(change =>
        {
            change.Property(c => c.OldLimitGbp).HasPrecision(12, 2);
            change.Property(c => c.NewLimitGbp).HasPrecision(12, 2);
        });
        modelBuilder.Entity<Listing>(listing =>
        {
            listing.HasOne(l => l.Shop).WithMany().OnDelete(DeleteBehavior.Restrict);
            listing.HasIndex(l => new { l.Source, l.ShopId, l.ExternalId }).IsUnique();
            listing.HasIndex(l => l.NextCheckAt);
        });
        modelBuilder.Entity<PricePoint>(point =>
        {
            point.HasOne<Listing>().WithMany().HasForeignKey(p => p.ListingId).OnDelete(DeleteBehavior.Restrict);
            point.HasIndex(p => new { p.ListingId, p.CheckedAt });
            point.Property(p => p.Price).HasPrecision(12, 2);
            point.Property(p => p.Delivery).HasPrecision(12, 2);
            // A word rather than a number, so reordering the list in code can't change what old rows mean.
            point.Property(p => p.Condition).HasConversion<string>();
        });

        modelBuilder.Entity<User>().HasIndex(user => user.LoginId).IsUnique();
        modelBuilder.Entity<ProductWatch>(watch =>
        {
            watch.HasOne<User>().WithMany().HasForeignKey(w => w.OwnerId).OnDelete(DeleteBehavior.Restrict);
            watch.Property(w => w.TargetPrice).HasPrecision(12, 2);
        });
        modelBuilder.Entity<WatchListing>(listing =>
        {
            listing.HasKey(l => new { l.OwnerId, l.ListingId });
            listing.HasOne<User>().WithMany().HasForeignKey(l => l.OwnerId).OnDelete(DeleteBehavior.Restrict);
            listing.HasOne<Listing>().WithMany().HasForeignKey(l => l.ListingId).OnDelete(DeleteBehavior.Restrict);
            listing.HasOne<ProductWatch>().WithMany().HasForeignKey(l => l.WatchId).OnDelete(DeleteBehavior.Restrict);
        });
        // These three aren't linked to the watch, because the app from before them must still be able to delete one.
        modelBuilder.Entity<WatchPause>().HasKey(pause => new { pause.WatchId, pause.PausedAt });
        modelBuilder.Entity<WatchDestination>().HasKey(choice => new { choice.WatchId, choice.DestinationId });
        modelBuilder.Entity<Alert>(alert =>
        {
            alert.HasIndex(a => new { a.OwnerId, a.CreatedAt });
            alert.Property(a => a.Type).HasConversion<string>();
            alert.Property(a => a.Price).HasPrecision(12, 2);
        });
        modelBuilder.Entity<NotificationDestination>(destination =>
        {
            destination.HasIndex(d => d.OwnerId);
            destination.Property(d => d.Type).HasConversion<string>();
        });
        modelBuilder.Entity<NotificationBrowser>().HasIndex(browser => browser.OwnerId);
        // Not linked to alerts or destinations, so either can be deleted without waiting for these.
        modelBuilder.Entity<NotificationDelivery>(delivery =>
        {
            delivery.HasIndex(d => new { d.AlertId, d.DestinationId }).IsUnique();
            delivery.HasIndex(d => d.Status);
            delivery.Property(d => d.Status).HasConversion<string>();
        });
        modelBuilder.Entity<WatchRequest>(request =>
        {
            request.HasKey(r => new { r.OwnerId, r.RequestId });
            request.HasOne<User>().WithMany().HasForeignKey(r => r.OwnerId).OnDelete(DeleteBehavior.Restrict);
        });

        var entities = modelBuilder.Model.GetEntityTypes().ToList();
        // Rename every table first, because the names of keys and indexes include them.
        foreach (var entity in entities) entity.SetTableName(SnakeCase(entity.ClrType.Name));
        foreach (var entity in entities)
        {
            foreach (var property in entity.GetProperties()) property.SetColumnName(SnakeCase(property.Name));
            foreach (var key in entity.GetKeys()) key.SetName(SnakeCase(key.GetName()!));
            foreach (var key in entity.GetForeignKeys()) key.SetConstraintName(SnakeCase(key.GetConstraintName()!));
            foreach (var index in entity.GetIndexes()) index.SetDatabaseName(SnakeCase(index.GetDatabaseName()!));
        }
    }

    private static string SnakeCase(string name) => WordStart().Replace(name, "_").ToLowerInvariant();

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])")]
    private static partial Regex WordStart();
}

/// <summary>PostgreSQL, used at home and in tests. It's separate from DSQL because each needs its own migrations.</summary>
public sealed class PostgresContext(DbContextOptions<PostgresContext> options) : PounceContext(options)
{
    public static DbContextOptions<PostgresContext> Options(string connection) =>
        new DbContextOptionsBuilder<PostgresContext>().UseNpgsql(connection, npgsql => npgsql.EnableRetryOnFailure()).Options;
}
