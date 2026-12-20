using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using VeloTime.Module.Common;
using VeloTime.Module.Conditions.Model;

namespace VeloTime.Module.Conditions.Storage;

public sealed class ConditionsDbContext(DbContextOptions<ConditionsDbContext> options) : BaseDbContext(options)
{
    public DbSet<ConditionsSource> Sources => Set<ConditionsSource>();
    public DbSet<ConditionsReading> Readings => Set<ConditionsReading>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("conditions");

        modelBuilder.Entity<ConditionsSource>(entity =>
        {
            entity.ToTable("source");
            entity.HasKey(source => source.Id);
            entity.Property(source => source.Id).ValueGeneratedNever();
            entity.Property(source => source.Kind).HasConversion<string>().HasMaxLength(32);
            entity.Property(source => source.SensorKey).HasMaxLength(120).HasDefaultValue("");
            entity.Property(source => source.Placement).HasConversion<string>().HasMaxLength(16);
            entity.HasIndex(source => new { source.FacilityId, source.Kind, source.SensorKey }).IsUnique();
            entity.HasIndex(source => source.NextFetchAt);
            entity.Property(source => source.LastModified).HasMaxLength(64);
            entity.Property(source => source.LastQuery).HasMaxLength(200);
            entity.Property(source => source.LastError).HasMaxLength(500);
            entity.Property(source => source.Station).HasMaxLength(32);
            entity.Property(source => source.StationName).HasMaxLength(200);
        });

        modelBuilder.Entity<ConditionsReading>(entity =>
        {
            entity.ToTable("reading");
            entity.HasKey(reading => new { reading.SourceId, reading.Time });
            entity.HasIndex(reading => new { reading.FacilityId, reading.Time });
            entity.HasOne<ConditionsSource>().WithMany().HasForeignKey(reading => reading.SourceId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

public sealed class ConditionsDbContextFactory : IDesignTimeDbContextFactory<ConditionsDbContext>
{
    public ConditionsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<ConditionsDbContext>();
        options.UseNpgsql(
            Environment.GetEnvironmentVariable("ConnectionStrings__velotimedb")
                ?? "Host=localhost;Port=25432;Database=velotimedb;Username=velotime",
            postgres => postgres.MigrationsHistoryTable("__ef_migrations_history", "ef"));
        options.UseSnakeCaseNamingConvention();
        return new ConditionsDbContext(options.Options);
    }
}
