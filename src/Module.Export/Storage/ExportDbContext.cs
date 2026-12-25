using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using VeloTime.Module.Common;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Export.Model;

namespace VeloTime.Module.Export.Storage;

/// <summary>The <c>export</c> schema: service connections, export jobs, riders' lap points, shared rate-limit pauses and the Data Protection key ring.</summary>
public sealed class ExportDbContext(DbContextOptions<ExportDbContext> options) : BaseDbContext(options), IDataProtectionKeyContext
{
    public DbSet<ExportConnection> Connections => Set<ExportConnection>();
    public DbSet<ExportJob> Jobs => Set<ExportJob>();
    public const string LiveJobIndex = "ux_job_live";
    public DbSet<ExportRateLimit> RateLimits => Set<ExportRateLimit>();
    public DbSet<ExportSessionWatch> SessionWatches => Set<ExportSessionWatch>();
    public DbSet<ExportLapPointChoice> LapPointChoices => Set<ExportLapPointChoice>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("export");

        modelBuilder.Entity<ExportConnection>(entity =>
        {
            entity.ToTable("connection");
            entity.HasKey(c => new { c.UserId, c.Provider });
            entity.Property(c => c.Provider).HasMaxLength(32);
            entity.Property(c => c.RemoteAccountId).HasMaxLength(64);
            entity.HasIndex(c => new { c.Provider, c.RemoteAccountId });
            entity.Property(c => c.Scopes).HasMaxLength(200);
            entity.Property(c => c.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(c => c.TextLanguage).HasMaxLength(16);
            entity.Property(c => c.TextNumberLocale).HasMaxLength(35);
            entity.Property(c => c.TextDistanceUnit).HasMaxLength(8);
            entity.Property(c => c.TextSpeedUnit).HasMaxLength(8);
            entity.HasIndex(c => c.ReconnectNoticeDueAt).HasFilter("reconnect_notice_id IS NOT NULL");
        });

        modelBuilder.Entity<ExportJob>(entity =>
        {
            entity.ToTable("job");
            entity.HasKey(j => j.Id);
            entity.Property(j => j.Id).ValueGeneratedNever();
            entity.Property(j => j.Provider).HasMaxLength(32);
            entity.Property(j => j.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(j => j.Format).HasMaxLength(8);
            entity.Property(j => j.Name).HasMaxLength(ExportLimits.MaximumNameLength);
            entity.Property(j => j.Description).HasMaxLength(ExportLimits.MaximumDescriptionLength);
            entity.Property(j => j.ContentHash).HasMaxLength(64);
            entity.Property(j => j.ExternalId).HasMaxLength(100);
            entity.Property(j => j.UploadId).HasMaxLength(64);
            entity.Property(j => j.RemoteActivityId).HasMaxLength(64);
            entity.Property(j => j.Error).HasMaxLength(500);
            entity.HasIndex(j => new { j.UserId, j.SessionId });
            // One live export per session and service, also under concurrent requests (ExportJobService.QueueAsync).
            entity.HasIndex(j => new { j.UserId, j.SessionId, j.Provider })
                .IsUnique()
                .HasDatabaseName(ExportDbContext.LiveJobIndex)
                .HasFilter("status IN ('Queued', 'Processing', 'Done', 'Duplicate')");
            entity.HasIndex(j => new { j.Status, j.NextAttemptAt });
            entity.HasIndex(j => new { j.Provider, j.RemoteActivityId });
            // Title and description updates waiting for the upload worker.
            entity.HasIndex(j => j.UpdateDueAt).HasFilter("update_due_at IS NOT NULL");
        });

        modelBuilder.Entity<ExportSessionWatch>(entity =>
        {
            entity.ToTable("session_watch");
            entity.HasKey(w => w.SessionId);
            entity.Property(w => w.SessionId).ValueGeneratedNever();
            entity.Property(w => w.LastError).HasMaxLength(500);
            entity.HasIndex(w => w.DueAt);
            entity.HasIndex(w => w.UserId);
        });

        modelBuilder.Entity<ExportLapPointChoice>(entity =>
        {
            entity.ToTable("lap_point_choice");
            entity.HasKey(c => new { c.UserId, c.FacilityId });
        });

        modelBuilder.Entity<ExportRateLimit>(entity =>
        {
            entity.ToTable("rate_limit");
            entity.HasKey(r => r.Provider);
            entity.Property(r => r.Provider).HasMaxLength(32);
        });

        modelBuilder.Entity<DataProtectionKey>().ToTable("data_protection_key");
    }
}

public sealed class ExportDbContextFactory : IDesignTimeDbContextFactory<ExportDbContext>
{
    public ExportDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<ExportDbContext>()
        .UseNpgsql("Host=localhost;Database=velotime", o => o.MigrationsHistoryTable("__ef_migrations_history", "ef"))
        .UseSnakeCaseNamingConvention()
        .Options);
}
