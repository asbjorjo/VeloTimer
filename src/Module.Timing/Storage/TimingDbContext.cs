using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using VeloTime.Module.Common;
using VeloTime.Module.Timing.Model;

namespace VeloTime.Module.Timing.Storage;

public class TimingDbContext : BaseDbContext
{
    public TimingDbContext(DbContextOptions<TimingDbContext> options) : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("timing");

        modelBuilder.Entity<Passing>(e =>
        {
            e.HasOne(p => p.TimingPoint)
                .WithMany()
                .IsRequired()
                .OnDelete(DeleteBehavior.ClientNoAction);
            e.HasOne(p => p.Transponder)
                .WithMany()
                .IsRequired()
                .OnDelete(DeleteBehavior.ClientNoAction);
            e.HasOne(p => p.Installation)
                .WithMany()
                .IsRequired()
                .OnDelete(DeleteBehavior.ClientNoAction);
            // Observation identity: an agent's passing ID is unique within its installation.
            e.HasIndex(p => new { p.InstallationId, p.SourcePassingId }).IsUnique();
            // One recorded fact per transponder, timing point and instant.
            e.HasIndex(p => new {p.TransponderId, p.Time, p.TimingPointId}).IsUnique();
            // Adjacent-passing reads: previous passing per installation and transponder, ordered by (Time, Id).
            e.HasIndex(p => new { p.InstallationId, p.TransponderId, p.Time, p.Id });
            e.HasIndex(p => p.Time);
            // Loop health reads: passings per timing point over a time range.
            e.HasIndex(p => new { p.TimingPointId, p.Time });
            if (Database.IsNpgsql())
            {
                // Keeps low-signal counts per loop cheap; most passings carry no warning.
                e.HasIndex(p => new { p.TimingPointId, p.Time }, "ix_passing_timing_point_id_time_warning")
                    .HasFilter("low_strength OR low_hits OR low_battery");
            }
        });

        modelBuilder.Entity<PassingConflict>(e =>
        {
            e.HasIndex(c => new
            {
                c.InstallationId, c.SourcePassingId, c.Reason, c.TransponderId, c.TimingPointId, c.Time,
                c.LowBattery, c.LowStrength, c.LowHits, c.Strength, c.Hits
            }).IsUnique().AreNullsDistinct(false);
            e.HasIndex(c => c.LastSeenAt);
        });

        modelBuilder.Entity<RejectedPassing>(e =>
        {
            e.HasIndex(r => new { r.AgentId, r.SourcePassingId }).IsUnique();
            e.HasIndex(r => r.LastSeenAt);
        });

        modelBuilder.Entity<LoopStatusSample>(e =>
        {
            e.ToTable("loop_status");
            e.HasOne<TimingPoint>().WithMany().HasForeignKey(s => s.TimingPointId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Installation>().WithMany().HasForeignKey(s => s.InstallationId).OnDelete(DeleteBehavior.Cascade);
            // Natural key: one sample per loop and decoder instant, so redelivery and replay insert nothing.
            e.HasIndex(s => new { s.TimingPointId, s.Time }).IsUnique();
            e.HasIndex(s => new { s.InstallationId, s.Time });
        });

        modelBuilder.Entity<LoopStatusRollup>(e =>
        {
            e.HasKey(r => new { r.TimingPointId, r.BucketStart });
            e.HasOne<TimingPoint>().WithMany().HasForeignKey(r => r.TimingPointId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Installation>().WithMany().HasForeignKey(r => r.InstallationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(r => new { r.InstallationId, r.BucketStart });
        });

        modelBuilder.Entity<TimingPoint>(e =>
        {
            e.HasIndex(tp => new { tp.InstallationId, tp.SystemId }).IsUnique();
        });

        modelBuilder.Entity<Transponder>(e =>
        {
            e.Property(transponder => transponder.Label).UsePropertyAccessMode(PropertyAccessMode.Property);
            e.HasDiscriminator(t => t.Type)
                .HasValue<MylapsProChipTransponder>(TransponderType.MylapsProChip);
            e.HasIndex(t => new { t.Type, t.SystemId }).IsUnique();
        });

        modelBuilder.Entity<Installation>(e =>
        {
            var capabilities = e.Property(i => i.AgentCapabilities)
                .HasConversion(AgentCapabilityJson.Converter, AgentCapabilityJson.Comparer)
                .IsRequired();
            if (Database.IsNpgsql()) capabilities.HasColumnType("jsonb");
            e.HasIndex(i => i.AgentId).IsUnique();
            e.Property(i => i.AgentStatus).HasConversion<string>().HasMaxLength(16);
            e.HasMany(i => i.TimingPoints)
                .WithOne(tp => tp.Installation)
                .IsRequired();
            e.HasMany(i => i.FacilityAssignments)
                .WithOne(a => a.Installation)
                .HasForeignKey(a => a.InstallationId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AgentCredential>(e =>
        {
            e.HasOne<Installation>().WithMany().HasForeignKey(c => c.InstallationId).OnDelete(DeleteBehavior.Cascade);
            e.Property(c => c.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(c => c.SecretHash).HasMaxLength(64);
            e.HasIndex(c => c.SecretHash).IsUnique();
            e.HasIndex(c => new { c.InstallationId, c.Kind });
        });
        modelBuilder.Entity<AgentConfigurationSchema>(e =>
        {
            e.Property(s => s.AgentType).HasMaxLength(64);
            e.Property(s => s.ContentHash).HasMaxLength(64);
            e.Property(s => s.AgentVersion).HasMaxLength(128);
            var sections = e.Property(s => s.SectionsJson);
            if (Database.IsNpgsql()) sections.HasColumnType("jsonb");
            e.HasIndex(s => new { s.AgentType, s.ContentHash }).IsUnique();
            e.HasIndex(s => new { s.AgentType, s.ReportedAt });
        });
        modelBuilder.Entity<Installation>()
            .HasOne<AgentConfigurationSchema>().WithMany().HasForeignKey(i => i.ConfigurationSchemaId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<AgentConfigurationVersion>(e =>
        {
            e.HasOne<Installation>().WithMany().HasForeignKey(v => v.InstallationId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AgentConfigurationSchema>().WithMany().HasForeignKey(v => v.SchemaId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(v => new { v.InstallationId, v.Version }).IsUnique();
            e.Property(v => v.Comment).HasMaxLength(500);
            var values = e.Property(v => v.ValuesJson);
            if (Database.IsNpgsql()) values.HasColumnType("jsonb");
            var secrets = e.Property(v => v.SecretKeys).HasConversion(StringListJson.Converter, StringListJson.Comparer).IsRequired();
            if (Database.IsNpgsql()) secrets.HasColumnType("jsonb");
            var changed = e.Property(v => v.ChangedSecretKeys).HasConversion(StringListJson.Converter, StringListJson.Comparer).IsRequired();
            if (Database.IsNpgsql()) changed.HasColumnType("jsonb");
        });
        modelBuilder.Entity<AgentConfigurationSecret>(e =>
        {
            e.HasKey(s => new { s.InstallationId, s.Path });
            e.HasOne<Installation>().WithMany().HasForeignKey(s => s.InstallationId).OnDelete(DeleteBehavior.Cascade);
            e.Property(s => s.Path).HasMaxLength(200);
        });
        modelBuilder.Entity<AgentConfigurationStatus>(e =>
        {
            e.HasKey(s => s.InstallationId);
            e.HasOne<Installation>().WithOne().HasForeignKey<AgentConfigurationStatus>(s => s.InstallationId).OnDelete(DeleteBehavior.Cascade);
            e.Property(s => s.State).HasMaxLength(32);
            var errors = e.Property(s => s.Errors).HasConversion(StringListJson.Converter, StringListJson.Comparer).IsRequired();
            if (Database.IsNpgsql()) errors.HasColumnType("jsonb");
            var overrides = e.Property(s => s.LocalOverrides).HasConversion(StringListJson.Converter, StringListJson.Comparer).IsRequired();
            if (Database.IsNpgsql()) overrides.HasColumnType("jsonb");
        });
        modelBuilder.Entity<PassingReplayRequest>(e =>
        {
            e.HasOne<Installation>().WithMany().HasForeignKey(r => r.InstallationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(r => new { r.InstallationId, r.CreatedAt });
            e.HasIndex(r => new { r.State, r.ExpiresAt });
            e.Property(r => r.State).HasConversion<string>().HasMaxLength(32);
            e.Property(r => r.Mode).HasMaxLength(32);
            e.Property(r => r.AgentId);
            e.Property(r => r.Note).HasMaxLength(500);
            var loops = e.Property(r => r.LoopIds)
                .HasConversion(StringListJson.Converter, StringListJson.Comparer)
                .IsRequired();
            if (Database.IsNpgsql()) loops.HasColumnType("jsonb");
            var rejectReasons = e.Property(r => r.AgentRejectReasons)
                .HasConversion(RejectReasonJson.Converter, RejectReasonJson.Comparer)
                .IsRequired();
            if (Database.IsNpgsql()) rejectReasons.HasColumnType("jsonb");
        });
        modelBuilder.Entity<InstallationFacilityAssignment>(e =>
        {
            e.HasIndex(a => new { a.InstallationId, a.ValidFromUtc }).IsUnique();
            e.HasIndex(a => a.FacilityId);
            if (Database.IsNpgsql())
            {
                e.ToTable(t => t.HasCheckConstraint("ck_installation_facility_assignment_interval",
                    "valid_from_utc IS NULL OR valid_to_utc IS NULL OR valid_from_utc < valid_to_utc"));
            }
        });
        modelBuilder.Entity<TransponderOwner>(e =>
        {
            e.HasKey(t => t.Id);
            e.HasOne(t => t.Transponder)
                .WithMany(t => t.Owners)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(t => t.OwnedFrom)
                .IsRequired();
        });

        base.OnModelCreating(modelBuilder);
    }
}

public class TimingDbContextFactory : IDesignTimeDbContextFactory<TimingDbContext>
{
    public TimingDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<TimingDbContext>();
        optionsBuilder.UseNpgsql(
            "Host=localhost;port=25432;Database=velotime;Username=velotime;Password=velotime",
            options =>
            {
                options.MigrationsHistoryTable("__ef_migrations_history", "ef");
            });
        optionsBuilder.UseSnakeCaseNamingConvention();
        return new TimingDbContext(optionsBuilder.Options);
    }
}
