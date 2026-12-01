using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;

namespace VeloTime.Module.Statistics.Storage;

public class StatisticsDbContext : BaseDbContext
{
    public StatisticsDbContext(DbContextOptions<StatisticsDbContext> options) : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("statistics");
        if (Database.IsNpgsql())
        {
            // PostgreSQL literal substring searches on public profile names use gin_trgm_ops.
            modelBuilder.HasPostgresExtension("public", "pg_trgm");
        }

        modelBuilder.Entity<PassingFact>(e =>
        {
            e.HasKey(p => p.PassingId);
            // Session expansion and loading scan one transponder's facts by time.
            e.HasIndex(p => new { p.TransponderId, p.Time, p.PassingId })
                .HasDatabaseName("ix_passing_fact_transponder_time");
            e.HasIndex(p => new { p.Time, p.TransponderId })
                .HasDatabaseName("ix_passing_fact_time_transponder");
        });
        modelBuilder.Entity<RecomputeRequest>(e =>
        {
            e.Property(r => r.Id).UseIdentityByDefaultColumn();
            e.Property(r => r.Reason).HasConversion<string>().HasMaxLength(32);
            e.Property(r => r.LastError).HasMaxLength(2000);
            e.HasIndex(r => new { r.TransponderId, r.Id }).HasDatabaseName("ix_recompute_request_transponder_id");
            e.HasIndex(r => new { r.NotBeforeUtc, r.Id }).HasDatabaseName("ix_recompute_request_not_before_id");
            // Recompute job progress counts the job's remaining requests.
            e.HasIndex(r => r.CausationId).HasDatabaseName("ix_recompute_request_causation");
        });
        modelBuilder.Entity<RecomputeJob>(e =>
        {
            e.Property(j => j.Note).HasMaxLength(500);
            e.HasIndex(j => new { j.CreatedAtUtc, j.Id }).HasDatabaseName("ix_recompute_job_created_id");
        });
        modelBuilder.Entity<UnresolvedPassing>(e =>
        {
            e.HasKey(p => p.PassingId);
            e.Property(p => p.Reason).HasConversion<string>().HasMaxLength(32);
            // The worker replaces one transponder's rows over a cluster's time span.
            e.HasIndex(p => new { p.TransponderId, p.Time }).HasDatabaseName("ix_unresolved_passing_transponder_time");
        });
        modelBuilder.Entity<ManualDecisionReview>(e =>
        {
            e.Property(r => r.Outcome).HasConversion<string>().HasMaxLength(32);
            e.Property(r => r.Note).HasMaxLength(500);
            e.HasIndex(r => new { r.CreatedAtUtc, r.Id }).HasDatabaseName("ix_manual_decision_review_created_id");
            e.HasIndex(r => r.EntryId).HasDatabaseName("ix_manual_decision_review_entry");
        });
        modelBuilder.Entity<Sample>(e =>
        {
            // Deterministic identity: one sample per pair of consecutive passings.
            e.HasIndex(s => new { s.StartPassingId, s.EndPassingId })
                .IsUnique()
                .HasDatabaseName("ux_sample_passings");
            // The recompute worker diffs one transponder's samples by time range.
            e.HasIndex(s => new { s.TransponderId, s.TimeStart, s.TimeEnd })
                .HasDatabaseName("ix_sample_transponder_time");
            e.HasIndex(s => new { s.TransponderId, s.FacilityId, s.TimeEnd, s.TimeStart })
                .HasDatabaseName("ix_sample_transponder_facility_attempt");
            e.HasIndex(s => s.SessionId).HasDatabaseName("ix_sample_session");
        });
        modelBuilder.Entity<RiderSessionItemPreference>(e =>
        {
            e.HasKey(p => new { p.UserId, p.StatisticsItemId });
            e.HasOne<StatisticsItem>().WithMany().HasForeignKey(p => p.StatisticsItemId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<RidingSession>(e =>
        {
            // No foreign keys from samples or entries: the worker replaces sessions, samples and entries together,
            // and a moved row may point at a session inserted later in the same transaction.
            e.HasIndex(s => new { s.TransponderId, s.TimeStart, s.TimeEnd })
                .HasDatabaseName("ix_riding_session_transponder_time");
            e.HasIndex(s => new { s.FacilityId, s.TimeEnd })
                .HasDatabaseName("ix_riding_session_facility_time");
            // A rider's own session list, newest first.
            e.HasIndex(s => new { s.StatsProfileUserId, s.TimeStart })
                .HasDatabaseName("ix_riding_session_owner_time");
        });
        modelBuilder.Entity<StatisticsItem>(e =>
        {
            e.Property(item => item.DistanceMode).HasDefaultValue(StatisticsDistanceMode.Fixed);
            if (Database.IsNpgsql())
            {
                e.ToTable(t => t.HasCheckConstraint("ck_statistics_item_duration_bounds",
                    "(min_duration IS NULL OR min_duration > INTERVAL '0 seconds') AND " +
                    "(max_duration IS NULL OR max_duration > INTERVAL '0 seconds') AND " +
                    "(min_duration IS NULL OR max_duration IS NULL OR min_duration <= max_duration)"));
            }
        });
        modelBuilder.Entity<StatisticsItemConfig>(e =>
        {
            if (Database.IsNpgsql())
            {
                e.ToTable(t => t.HasCheckConstraint("ck_statistics_item_config_duration_bounds",
                    "(min_duration IS NULL OR min_duration > INTERVAL '0 seconds') AND " +
                    "(max_duration IS NULL OR max_duration > INTERVAL '0 seconds') AND " +
                    "(min_duration IS NULL OR max_duration IS NULL OR min_duration <= max_duration)"));
            }
        });
        modelBuilder.Entity<SimpleStatisticsItemConfig>(e =>
        {
            e.HasOne(s => s.StatisticsItem)
                .WithMany()
                .IsRequired()
                .OnDelete(DeleteBehavior.ClientNoAction);
            e.HasIndex(s => new { s.StatisticsItemId, s.CoursePointStart, s.CoursePointEnd });
            e.Property(s => s.RequiredCoursePointIds).IsRequired();
            if (Database.IsNpgsql())
            {
                e.Property(s => s.RequiredCoursePointIds).HasDefaultValue(Array.Empty<Guid>());
            }

        });
        modelBuilder.Entity<MultiStatisticsItemConfig>(e =>
        {
            e.HasOne(m => m.StatisticsItem)
                .WithMany()
                .IsRequired()
                .OnDelete(DeleteBehavior.ClientNoAction);
            e.HasIndex(m => new { m.StatisticsItemId, m.ParentConfigId });
        });
        modelBuilder.Entity<StatisticsConfigVersion>(e =>
        {
            e.HasOne(v => v.StatisticsItemConfig)
                .WithMany()
                .HasForeignKey(v => v.StatisticsItemConfigId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(v => v.DistanceMode).HasDefaultValue(StatisticsDistanceMode.Fixed);
            e.Property(v => v.RequiredCoursePointIds).IsRequired();
            e.HasIndex(v => new { v.StatisticsItemConfigId, v.ValidFromUtc }).IsUnique()
                .HasDatabaseName("ux_statistics_config_version_config_from");
            e.HasIndex(v => v.StatisticsItemId).HasDatabaseName("ix_statistics_config_version_item");
            if (Database.IsNpgsql())
            {
                e.ToTable(t => t.HasCheckConstraint("ck_statistics_config_version_interval",
                    "valid_from_utc IS NULL OR valid_to_utc IS NULL OR valid_from_utc < valid_to_utc"));
            }
        });
        modelBuilder.Entity<StatisticsEntry>(e =>
        {
            e.Property(s => s.IsValid).HasDefaultValue(true);
            e.Property(s => s.RequiredCoursePointsSatisfied).HasDefaultValue(true);
            e.Property(s => s.ManualInvalidationNote).HasMaxLength(500);
            if (Database.IsNpgsql())
            {
                e.ToTable(t => t.HasCheckConstraint("ck_statistics_entry_validity",
                    "(is_valid AND invalid_reason IS NULL) OR " +
                    "(NOT is_valid AND invalid_reason IS NOT NULL AND invalid_reason IN (0, 1, 2, 3, 4, 5)) AND " +
                    "(invalid_reason IS DISTINCT FROM 5 OR " +
                    "(manual_invalidation_changed_by_user_id IS NOT NULL AND " +
                    "manual_invalidation_changed_at_utc IS NOT NULL))"));
            }
            e.HasIndex(s => new { s.StatisticsItemId, s.Id })
                .IsCreatedConcurrently();
            // Unfiltered administrative pages need time-first ordering without equality prefixes.
            // One B-tree supports newest-first backward and previous-page forward scans.
            // The included columns let the public best-results window (Today, best in the last
            // 30 days) run as an index-only scan over the time range instead of a heap scan.
            e.HasIndex(s => new { s.TimeEnd, s.Id })
                .IncludeProperties(s => new
                {
                    s.IsValid, s.StatisticsItemId, s.StatsProfileUserId, s.Duration, s.Speed, s.FacilityId
                })
                .IsCreatedConcurrently()
                .HasDatabaseName("ix_statistics_entry_time_end_id");
            // Hall of Fame: one short probe per public profile finds its best valid entry
            // (time categories by duration, all-facility lap by speed), and the lap totals
            // aggregate streams per profile as an index-only scan, also when filtered to one facility
            // (info-screen leaderboards and lap totals). PostgreSQL-only: the
            // partial-index filter uses the snake_case column name.
            if (Database.IsNpgsql())
            {
                e.HasIndex(s => new { s.StatisticsItemId, s.StatsProfileUserId, s.Duration, s.TimeEnd, s.Id })
                    .IncludeProperties(s => new { s.DistanceMetres, s.FacilityId })
                    .HasFilter("is_valid")
                    .IsCreatedConcurrently()
                    .HasDatabaseName("ix_statistics_entry_hall_of_fame_duration");
                e.HasIndex(s => new { s.StatisticsItemId, s.StatsProfileUserId, s.Speed, s.TimeEnd, s.Id })
                    .IsDescending(false, false, true, false, false)
                    .HasFilter("is_valid")
                    .IsCreatedConcurrently()
                    .HasDatabaseName("ix_statistics_entry_hall_of_fame_speed");
                // StatisticsEntryHours: the triggers recompute one (item, profile, facility, hour) from this range.
                e.HasIndex(s => new { s.StatisticsItemId, s.StatsProfileUserId, s.FacilityId, s.TimeEnd })
                    .IncludeProperties(s => new { s.Duration, s.Id, s.DistanceMetres })
                    .HasFilter("is_valid")
                    .IsCreatedConcurrently()
                    .HasDatabaseName("ix_statistics_entry_profile_facility_time");
            }
            // One non-partial B-tree per sort supports both directions and UUID ties.
            e.HasIndex(s => new { s.Duration, s.Id })
                .IsCreatedConcurrently()
                .HasDatabaseName("ix_statistics_entry_duration_id");
            e.HasIndex(s => new { s.Speed, s.Id })
                .IsCreatedConcurrently()
                .HasDatabaseName("ix_statistics_entry_speed_id");
            // Admin entries filtered by statistics item and sorted by duration or speed: keyset
            // pages scan only that item's entries in order, instead of walking the global sort
            // index and fetching rows from every other item to discard them.
            e.HasIndex(s => new { s.StatisticsItemId, s.Duration, s.Id })
                .IsCreatedConcurrently()
                .HasDatabaseName("ix_statistics_entry_item_duration_id");
            e.HasIndex(s => new { s.StatisticsItemId, s.Speed, s.Id })
                .IsCreatedConcurrently()
                .HasDatabaseName("ix_statistics_entry_item_speed_id");
            // A rider's results in one riding session.
            e.HasIndex(s => new { s.SessionId, s.StatsProfileUserId })
                .HasDatabaseName("ix_statistics_entry_session");
            e.HasOne(e => e.StatisticsItem)
                .WithMany()
                .IsRequired()
                .OnDelete(DeleteBehavior.ClientNoAction);
            e.HasOne(e => e.StatsProfile)
                .WithMany()
                .HasForeignKey(e => e.StatsProfileUserId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(s => new { s.StatisticsItemId, s.TransponderId, s.TimeStart, s.TimeEnd });
            e.HasIndex(s => new
                {
                    s.FacilityId,
                    s.StatisticsItemId,
                    s.StatisticsItemConfigId,
                    s.TimeEnd,
                    s.Id
                })
                .IsDescending(false, false, false, true, true)
                .IsCreatedConcurrently()
                .HasDatabaseName("ix_statistics_entry_facility_item_config_time_end_id");
        });
        modelBuilder.Entity<StatisticsEntryTotal>(e =>
        {
            // Maintained by triggers on statistics_entry (StatisticsEntryTotals); no foreign keys, so deletes that
            // cascade to entries only need the triggers to subtract them.
            e.HasKey(t => new { t.StatisticsItemId, t.StatsProfileUserId, t.FacilityId });
            e.Property(t => t.PositiveDistanceSum).HasColumnType("numeric");
        });
        modelBuilder.Entity<StatisticsEntryHour>(e =>
        {
            // Maintained by triggers on statistics_entry (StatisticsEntryHours); no foreign keys, like the totals.
            // The key serves one facility's window; the item index serves all-facility windows.
            e.HasKey(h => new { h.StatisticsItemId, h.FacilityId, h.HourStart, h.StatsProfileUserId });
            e.HasIndex(h => new { h.StatisticsItemId, h.HourStart }).HasDatabaseName("ix_statistics_entry_hour_item_hour");
            e.Property(h => h.PositiveDistanceSum).HasColumnType("numeric");
        });
        modelBuilder.Entity<StatsProfile>(p =>
        {
            p.HasKey(k => k.UserId);
            if (Database.IsNpgsql())
            {
                p.HasIndex(k => k.ProfileName)
                    .HasMethod("gin")
                    .HasOperators("gin_trgm_ops")
                    .HasFilter("is_public = TRUE")
                    .IsCreatedConcurrently()
                    .HasDatabaseName("ix_stats_profile_public_name_trgm");
            }
        });

        base.OnModelCreating(modelBuilder);
    }
}

public class StatisticsDbContextFactory : IDesignTimeDbContextFactory<StatisticsDbContext>
{
    public StatisticsDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<StatisticsDbContext>();
        optionsBuilder.UseNpgsql(
            "Host=localhost;port=25432;Database=velotime;Username=velotime;Password=velotime",
            options =>
            {
                options.MigrationsHistoryTable("__ef_migrations_history", "ef");
            });
        optionsBuilder.UseSnakeCaseNamingConvention();
        return new StatisticsDbContext(optionsBuilder.Options);
    }
}
