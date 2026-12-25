using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using VeloTime.Module.Common;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Model;

namespace VeloTime.Module.Displays.Storage;

public sealed class DisplaysDbContext(DbContextOptions<DisplaysDbContext> options) : BaseDbContext(options)
{
    public const string SlugIndex = "ix_display_slug";

    public DbSet<Display> Displays => Set<Display>();
    public DbSet<DisplayPage> Pages => Set<DisplayPage>();
    public DbSet<DisplayPanel> Panels => Set<DisplayPanel>();
    public DbSet<DisplayAsset> Assets => Set<DisplayAsset>();
    public DbSet<DisplayAssetUse> AssetUses => Set<DisplayAssetUse>();
    public DbSet<FacilityScreenAccess> ScreenAccess => Set<FacilityScreenAccess>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("displays");

        modelBuilder.Entity<Display>(entity =>
        {
            entity.ToTable("display");
            entity.HasKey(d => d.Id);
            entity.Property(d => d.Id).ValueGeneratedNever();
            entity.Property(d => d.Version).IsConcurrencyToken();
            entity.Property(d => d.Slug).HasMaxLength(DisplayLimits.MaximumSlugLength).UseCollation("C");
            entity.HasIndex(d => d.Slug).IsUnique().HasDatabaseName(SlugIndex);
            entity.HasIndex(d => d.FacilityId);
            entity.Property(d => d.Name).HasMaxLength(DisplayLimits.MaximumNameLength);
            entity.Property(d => d.Theme).HasConversion<string>().HasMaxLength(16);
            entity.Property(d => d.Language).HasConversion<string>().HasMaxLength(16);
            entity.Property(d => d.TimeZone).HasMaxLength(DisplayLimits.MaximumTimeZoneLength);
            entity.Property(d => d.UpdatedBy).HasMaxLength(200);
            entity.OwnsOne(d => d.Header, header => header.ToJson());
            entity.OwnsOne(d => d.Footer, footer => footer.ToJson());
            entity.HasMany(d => d.Pages).WithOne().HasForeignKey(p => p.DisplayId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(d => d.AssetUses).WithOne().HasForeignKey(u => u.DisplayId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FacilityScreenAccess>(entity =>
        {
            entity.ToTable("facility_screen_access");
            entity.HasKey(a => a.FacilityId);
            entity.Property(a => a.FacilityId).ValueGeneratedNever();
            entity.Property(a => a.Version).IsConcurrencyToken();
            entity.Property(a => a.Key).HasMaxLength(64);
            entity.Property(a => a.UpdatedBy).HasMaxLength(200);
        });

        modelBuilder.Entity<DisplayPage>(entity =>
        {
            entity.ToTable("display_page");
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Id).ValueGeneratedNever();
            entity.HasIndex(p => new { p.DisplayId, p.Order }).IsUnique();
            entity.Property(p => p.Title).HasMaxLength(DisplayLimits.MaximumTitleLength);
            entity.Property(p => p.Layout).HasConversion<string>().HasMaxLength(16);
            entity.HasMany(p => p.Panels).WithOne().HasForeignKey(p => p.PageId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DisplayPanel>(entity =>
        {
            entity.ToTable("display_panel");
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Id).ValueGeneratedNever();
            entity.HasIndex(p => new { p.PageId, p.Slot }).IsUnique();
            entity.Property(p => p.Kind).HasConversion<string>().HasMaxLength(16);
            entity.Property(p => p.Title).HasMaxLength(DisplayLimits.MaximumTitleLength);
            entity.Property(p => p.Settings).HasColumnType("jsonb");
        });

        modelBuilder.Entity<DisplayAsset>(entity =>
        {
            entity.ToTable("display_asset");
            entity.HasKey(a => a.Id);
            entity.Property(a => a.Id).ValueGeneratedNever();
            entity.Property(a => a.Name).HasMaxLength(DisplayLimits.MaximumAssetNameLength);
            entity.Property(a => a.ContentType).HasMaxLength(32);
            entity.Property(a => a.Sha256).HasMaxLength(64).IsFixedLength();
        });

        modelBuilder.Entity<DisplayAssetUse>(entity =>
        {
            entity.ToTable("display_asset_use");
            entity.HasKey(u => new { u.DisplayId, u.AssetId });
            entity.HasIndex(u => u.AssetId);
            entity.HasOne<DisplayAsset>().WithMany().HasForeignKey(u => u.AssetId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}

public sealed class DisplaysDbContextFactory : IDesignTimeDbContextFactory<DisplaysDbContext>
{
    public DisplaysDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<DisplaysDbContext>();
        options.UseNpgsql(
            Environment.GetEnvironmentVariable("ConnectionStrings__velotimedb")
                ?? "Host=localhost;Port=25432;Database=velotimedb;Username=velotime",
            postgres => postgres.MigrationsHistoryTable("__ef_migrations_history", "ef"));
        options.UseSnakeCaseNamingConvention();
        return new DisplaysDbContext(options.Options);
    }
}
