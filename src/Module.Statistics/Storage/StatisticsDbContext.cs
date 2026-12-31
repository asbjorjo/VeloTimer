using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Facilities.Interface.Sports;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Recompute;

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
            // The worker claims in (priority, id) order; without this index every claim sorted the whole backlog.
            // PostgreSQL-only (claims are): the expression and the filter use snake_case column names.
            if (Database.IsNpgsql())
            {
                e.Property(r => r.ClaimPriority)
                    .HasComputedColumnSql(RecomputeClaimOrder.PrioritySql, stored: true);
                e.HasIndex(r => new { r.ClaimPriority, r.Id }).HasDatabaseName("ix_recompute_request_claim")
                    .HasFilter("transponder_id IS NOT NULL");
            }
            // Recompute job progress counts the job's remaining requests.
            e.HasIndex(r => r.CausationId).HasDatabaseName("ix_recompute_request_causation");
        });
        modelBuilder.Entity<RecomputeJob>(e =>
        {
            e.Property(j => j.Note).HasMaxLength(500);
            e.Property(j => j.Trigger).HasConversion<string>().HasMaxLength(32);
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
            e.Property(r => r.Resolution).HasConversion<string>().HasMaxLength(32);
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
            e.HasIndex(s => new { s.TransponderId, s.FacilityKey, s.TimeEnd, s.TimeStart })
                .HasDatabaseName("ix_sample_transponder_facility_attempt");
            e.HasIndex(s => s.SessionId).HasDatabaseName("ix_sample_session");
        });
        modelBuilder.Entity<RiderSessionItemPreference>(e =>
        {
            e.HasKey(p => new { p.UserId, p.StatisticsItemId });
            e.HasOne<StatisticsItem>().WithMany().HasForeignKey(p => p.StatisticsItemId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<DeviceRecording>(e =>
        {
            e.Property(r => r.Source).HasMaxLength(16);
            e.Property(r => r.DeviceName).HasMaxLength(100);
            e.Property(r => r.ContentHash).HasMaxLength(64);
            // The same file twice for the same rider returns the existing recording.
            e.HasIndex(r => new { r.UserId, r.ContentHash }).IsUnique().HasDatabaseName("ux_device_recording_user_hash");
            // Session reads find a rider's recordings by time overlap.
            e.HasIndex(r => new { r.UserId, r.TimeStart, r.TimeEnd }).HasDatabaseName("ix_device_recording_user_time");
            e.HasOne(r => r.Data).WithOne().HasForeignKey<DeviceRecordingData>(d => d.RecordingId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<DeviceRecordingData>(e =>
        {
            e.HasKey(d => d.RecordingId);
            e.Property(d => d.Revision).IsConcurrencyToken();
        });
        modelBuilder.Entity<SessionPower>(e =>
        {
            // No foreign key to the session: the recompute replaces sessions while an upload may be writing this.
            e.HasKey(p => p.SessionId);
            e.Property(p => p.SessionId).ValueGeneratedNever();
            // A rider's rows, by time.
            e.HasIndex(p => new { p.UserId, p.TimeStart }).HasDatabaseName("ix_session_power_user_time");
        });
        modelBuilder.Entity<RiderTotalMass>(e =>
        {
            e.HasKey(m => new { m.UserId, m.ValidFrom });
        });
        modelBuilder.Entity<RaceEffortMark>(e =>
        {
            e.HasKey(m => new { m.UserId, m.StatisticsItemId, m.TransponderId, m.TimeEnd });
            e.HasOne<StatisticsItem>().WithMany().HasForeignKey(m => m.StatisticsItemId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<TeamTarget>(e => e.HasKey(t => new { t.TeamId, t.Metres }));
        modelBuilder.Entity<TeamEffortNote>(e =>
        {
            e.HasIndex(n => new { n.TeamId, n.At });
            e.HasIndex(n => n.WrittenByUserId);
            e.Property(n => n.Name).HasMaxLength(TeamEffortNote.MaxName);
            e.Property(n => n.Note).HasMaxLength(TeamEffortNote.MaxNote);
        });
        modelBuilder.Entity<TransponderBatteryWarning>(e =>
        {
            e.Property(w => w.LastError).HasMaxLength(2000);
            // One warning per session, so a recompute never warns twice about the same ride.
            e.HasIndex(w => w.SessionId).IsUnique().HasDatabaseName("ux_transponder_battery_warning_session");
            // The cooldown looks up a transponder's newest warning.
            e.HasIndex(w => new { w.TransponderId, w.DetectedAtUtc }).HasDatabaseName("ix_transponder_battery_warning_transponder_detected");
            // The delivery worker scans pending rows only.
            e.HasIndex(w => new { w.NotBeforeUtc, w.DetectedAtUtc }).HasDatabaseName("ix_transponder_battery_warning_pending")
                .HasFilter(Database.IsNpgsql() ? "delivered_at_utc IS NULL AND abandoned_at_utc IS NULL" : null);
        });
        modelBuilder.Entity<DernyTransponder>(e =>
        {
            e.HasKey(d => new { d.FacilityId, d.TransponderId });
            // The recompute looks up the facilities where a transponder is a derny.
            e.HasIndex(d => d.TransponderId).HasDatabaseName("ix_derny_transponder_transponder");
        });
        modelBuilder.Entity<DernyPresence>(e =>
        {
            e.HasKey(p => new { p.TransponderId, p.FacilityId, p.TimeStart });
            // Rider recomputes read the presences at a facility that overlap their cluster.
            e.HasIndex(p => new { p.FacilityId, p.TimeEnd, p.TimeStart }).HasDatabaseName("ix_derny_presence_facility_end");
        });
        modelBuilder.Entity<LeaderboardExclusion>(e =>
        {
            e.ToTable("leaderboard_exclusion");
            e.Property(p => p.Id).ValueGeneratedNever();
            e.Property(p => p.Kind).HasConversion<short>();
            e.Property(p => p.Reason).HasMaxLength(LeaderboardExclusionRules.MaximumReasonLength);
            // The recompute and the session page read the periods at a facility that overlap a time range.
            e.HasIndex(p => new { p.FacilityId, p.EndsAtUtc, p.StartsAtUtc }).HasDatabaseName("ix_leaderboard_exclusion_facility_end");
            if (Database.IsNpgsql())
                e.ToTable(t => t.HasCheckConstraint("ck_leaderboard_exclusion_period", "starts_at_utc < ends_at_utc"));
        });
        modelBuilder.Entity<FacilityConditionsHour>(e =>
        {
            e.ToTable("facility_conditions_hour");
            // The session page and the rider analysis look hours up by facility and hour.
            e.HasKey(h => new { h.FacilityId, h.HourStart });
            e.Property(h => h.Environment).HasMaxLength(16);
            e.Property(h => h.TemperatureSource).HasMaxLength(32);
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
            // Defaults keep rows written by the release before sports valid: every facility was track cycling.
            e.Property(s => s.SportType).HasConversion<string>().HasMaxLength(32).HasDefaultValue(SportProfiles.DefaultSport)
                .HasSentinel((SportType)(-1));
            e.Property(s => s.SessionGap).HasDefaultValue(SportProfiles.DefaultSessionGap).HasSentinel(TimeSpan.MinValue);
        });
        modelBuilder.Entity<StatisticsFacility>(e =>
        {
            // Facilities are few: a smallint key keeps every derived row and index entry small.
            e.HasKey(f => f.Key);
            e.HasIndex(f => f.Id).IsUnique().HasDatabaseName("ux_statistics_facility_id");
        });
        modelBuilder.Entity<StatisticsItem>(e =>
        {
            SurrogateKey(e, item => item.Key);
            e.Property(item => item.DistanceMode).HasDefaultValue(StatisticsDistanceMode.Fixed);
            e.Property(item => item.HallOfFameCategory).HasMaxLength(32);
            e.Property(item => item.Sport).HasConversion<string>().HasMaxLength(32);
            // A category is unique per sport; items for all sports (a null sport) share one namespace.
            // (SQLite test hosts keep NULLs distinct, so they need no filter; it would name the PostgreSQL column.)
            var category = e.HasIndex(item => new { item.Sport, item.HallOfFameCategory }).IsUnique()
                .HasDatabaseName("ux_statistics_item_sport_hall_of_fame_category");
            if (Database.IsNpgsql()) category.AreNullsDistinct(false).HasFilter("hall_of_fame_category IS NOT NULL");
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
            SurrogateKey(e, config => config.Key);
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
            e.Property(s => s.IntermediateCoursePointIds).IsRequired();
            // Existing Simple rows (and Multi rows, which share the table) read false.
            e.Property(s => s.SprintBreakdown).IsRequired().HasDefaultValue(false);
            // Existing Simple rows read All, the behaviour before the match existed.
            e.Property(s => s.RequiredCoursePointsMatch).HasDefaultValue(StatisticsRequiredPointsMatch.All);
            if (Database.IsNpgsql())
            {
                e.Property(s => s.RequiredCoursePointIds).HasDefaultValue(Array.Empty<Guid>());
                e.Property(s => s.IntermediateCoursePointIds).HasDefaultValue(Array.Empty<Guid>());
            }

        });
        modelBuilder.Entity<MultiStatisticsItemConfig>(e =>
        {
            e.HasOne(m => m.StatisticsItem)
                .WithMany()
                .IsRequired()
                .OnDelete(DeleteBehavior.ClientNoAction);
            e.HasIndex(m => new { m.StatisticsItemId, m.ParentConfigId });
            // Was SessionBestOnly; the column keeps its name so the release before keeps reading it during a rollout.
            e.Property(m => m.SetBestOnly).HasColumnName("session_best_only");
        });
        modelBuilder.Entity<StatisticsConfigVersion>(e =>
        {
            SurrogateKey(e, version => version.Key);
            e.HasOne(v => v.StatisticsItemConfig)
                .WithMany()
                .HasForeignKey(v => v.StatisticsItemConfigId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(v => v.DistanceMode).HasDefaultValue(StatisticsDistanceMode.Fixed);
            e.Property(v => v.RequiredCoursePointIds).IsRequired();
            e.Property(v => v.RequiredCoursePointsMatch).HasDefaultValue(StatisticsRequiredPointsMatch.All);
            e.Property(v => v.SetBestOnly).HasColumnName("session_best_only");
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
            e.Property(s => s.DernyPaced).HasDefaultValue(false);
            e.Property(s => s.LeaderboardExclusion).HasConversion<short>().HasDefaultValue(LeaderboardExclusionKind.None);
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
            // Unfiltered administrative pages need time-first ordering without equality prefixes.
            // One B-tree supports newest-first backward and previous-page forward scans.
            // The included columns let the public best-results window (Today, best in the last
            // 30 days) run as an index-only scan over the time range instead of a heap scan.
            e.HasIndex(s => new { s.TimeEnd, s.Id })
                .IncludeProperties(s => new
                {
                    s.IsValid, s.StatisticsItemKey, s.StatsProfileUserId, s.Duration, s.Speed, s.FacilityKey, s.LeaderboardExclusion
                })
                .IsCreatedConcurrently()
                .HasDatabaseName("ix_statistics_entry_time_end_id");
            // Best per rider: leaderboards and Hall of Fame time categories probe one (item, rider, facility) at a
            // time in duration order with LIMIT 1, for any window (time_end is checked inside the probe) and per
            // visible facility, taking the rider's minimum across facilities; the cost grows with riders, not history.
            // The speed index serves the all-facility lap category. PostgreSQL-only: the partial-index filter uses
            // the snake_case column name.
            if (Database.IsNpgsql())
            {
                // leaderboard_exclusion is included in both for the same reason as derny_paced: every public board skips it.
                // derny_paced is included so probes that skip derny-paced times stay index-only: the filter reads the
                // index tuple instead of the heap (a bool fits the tuple's alignment padding, so the index does not grow).
                e.HasIndex(s => new { s.StatisticsItemKey, s.StatsProfileUserId, s.FacilityKey, s.Duration, s.TimeEnd, s.Id })
                    .IncludeProperties(s => new { s.DernyPaced, s.LeaderboardExclusion })
                    .HasFilter("is_valid")
                    .IsCreatedConcurrently()
                    .HasDatabaseName("ix_statistics_entry_rider_best");
                e.HasIndex(s => new { s.StatisticsItemKey, s.StatsProfileUserId, s.Speed, s.TimeEnd, s.Id })
                    .IsDescending(false, false, true, false, false)
                    // Only the Hall of Fame reads it, and the Hall of Fame never shows derny-paced times.
                    .HasFilter("is_valid AND NOT derny_paced")
                    .IncludeProperties(s => s.LeaderboardExclusion)
                    .IsCreatedConcurrently()
                    .HasDatabaseName("ix_statistics_entry_hall_of_fame_speed");
            }
            // Admin entries sorted by duration or speed, which requires an item filter (durations of different items
            // do not compare): keyset pages scan only that item's entries in order. One non-partial B-tree per sort
            // supports both directions and UUID ties.
            e.HasIndex(s => new { s.StatisticsItemKey, s.Duration, s.Id })
                .IsCreatedConcurrently()
                .HasDatabaseName("ix_statistics_entry_item_duration_id");
            e.HasIndex(s => new { s.StatisticsItemKey, s.Speed, s.Id })
                .IsCreatedConcurrently()
                .HasDatabaseName("ix_statistics_entry_item_speed_id");
            // A rider's results in one riding session.
            e.HasIndex(s => new { s.SessionId, s.StatsProfileUserId })
                .HasDatabaseName("ix_statistics_entry_session");
            e.HasOne(e => e.StatisticsItem)
                .WithMany()
                .HasForeignKey(e => e.StatisticsItemKey)
                .HasPrincipalKey(i => i.Key)
                .IsRequired()
                .OnDelete(DeleteBehavior.ClientNoAction);
            e.HasOne(e => e.StatisticsItemConfig)
                .WithMany()
                .HasForeignKey(e => e.StatisticsItemConfigKey)
                .HasPrincipalKey(c => c.Key)
                .IsRequired()
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(e => e.Facility)
                .WithMany()
                .HasForeignKey(e => e.FacilityKey)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(e => e.StatsProfile)
                .WithMany()
                .HasForeignKey(e => e.StatsProfileUserId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(s => new { s.StatisticsItemKey, s.TransponderId, s.TimeStart, s.TimeEnd })
                .HasDatabaseName("ix_statistics_entry_item_transponder_time");
            // Cascading configuration deletes find their entries here.
            e.HasIndex(s => s.StatisticsItemConfigKey).HasDatabaseName("ix_statistics_entry_config");
            // Newest results of an item at a facility (info screen latest results, public results pages): read in
            // time order and stop at the page size. The configuration is included rather than a key column, so a
            // query without one (latest results) still reads in order; an item has one configuration per facility
            // in practice, so filtering by it costs little.
            e.HasIndex(s => new { s.FacilityKey, s.StatisticsItemKey, s.TimeEnd, s.Id })
                .IsDescending(false, false, true, true)
                .IncludeProperties(s => s.StatisticsItemConfigKey)
                .IsCreatedConcurrently()
                .HasDatabaseName("ix_statistics_entry_facility_item_time_end_id");
        });
        modelBuilder.Entity<StatisticsEntryTotal>(e =>
        {
            // Maintained by triggers on statistics_entry (StatisticsEntryTotals); no foreign keys, so deletes that
            // cascade to entries only need the triggers to subtract them.
            e.HasKey(t => new { t.StatisticsItemKey, t.StatsProfileUserId, t.FacilityKey });
            e.Property(t => t.PositiveDistanceSum).HasColumnType("numeric");
        });
        modelBuilder.Entity<StatisticsEntryHour>(e =>
        {
            // Maintained by triggers on statistics_entry (StatisticsEntryHours); no foreign keys, like the totals.
            // The key serves one facility's window; the item index serves all-facility windows.
            e.HasKey(h => new { h.StatisticsItemKey, h.FacilityKey, h.HourStart, h.StatsProfileUserId });
            e.HasIndex(h => new { h.StatisticsItemKey, h.HourStart }).HasDatabaseName("ix_statistics_entry_hour_item_hour");
            e.Property(h => h.PositiveDistanceSum).HasColumnType("numeric");
        });
        modelBuilder.Entity<StatsProfile>(p =>
        {
            p.HasKey(k => k.UserId);
            p.Property(k => k.Gender).HasMaxLength(16);
            // Expand step: birth_date replaced birth_year, which stays (unread, unwritten) while the previous release
            // still selects it during a rollout. Drop it in the next release (contract step).
            p.Property<int?>("LegacyBirthYear").HasColumnName("birth_year");
            if (Database.IsNpgsql())
            {
                // The ranking categories of RankingGroups.Genders; NULL is unset.
                p.ToTable(t => t.HasCheckConstraint("ck_stats_profile_gender", "gender IN ('Female', 'Male')"));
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

    /// <summary>A compact, database-generated alternate key that derived rows reference instead of the UUID.</summary>
    private void SurrogateKey<TEntity, TKey>(EntityTypeBuilder<TEntity> entity, Expression<Func<TEntity, TKey>> key)
        where TEntity : class
        where TKey : struct
    {
        var property = entity.Property(key).ValueGeneratedOnAdd();
        entity.HasAlternateKey(property.Metadata.Name);
        if (Database.IsNpgsql()) property.UseIdentityByDefaultColumn();
        else property.HasValueGenerator<SurrogateKeyGenerator<TEntity, TKey>>();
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
