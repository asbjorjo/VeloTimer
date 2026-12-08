using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Facilities.Interface;
using Microsoft.EntityFrameworkCore.Design;
using VeloTime.Module.Common;
using VeloTime.Module.Facilities.Model;

namespace VeloTime.Module.Facilities.Storage;

public class FacilityDbContext : BaseDbContext
{
    public FacilityDbContext(DbContextOptions<FacilityDbContext> options) : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("facility");

        modelBuilder.Entity<Facility>().Property(facility => facility.TimeZone).HasMaxLength(FacilityTimeZone.MaximumLength);

        var subscription = modelBuilder.Entity<FacilitySubscription>();
        subscription.ToTable("facility_subscription");
        subscription.HasKey(s => new { s.FacilityId, s.Feature });
        subscription.Property(s => s.Feature).HasMaxLength(32);
        subscription.Property(s => s.Source).HasMaxLength(32);
        subscription.Property(s => s.Note).HasMaxLength(FacilitySubscription.NoteMaxLength);
        subscription.Property(s => s.ChangedBy).HasMaxLength(200);
        subscription.Property(s => s.ValidUntilUtc).HasColumnName("valid_until_utc");
        subscription.Property(s => s.ChangedAtUtc).HasColumnName("changed_at_utc");
        subscription.Property(s => s.Version).IsConcurrencyToken();
        subscription.HasOne<Facility>().WithMany().HasForeignKey(s => s.FacilityId).OnDelete(DeleteBehavior.Restrict);

        var subscriptionChange = modelBuilder.Entity<FacilitySubscriptionChange>();
        subscriptionChange.ToTable("facility_subscription_change");
        subscriptionChange.Property(c => c.Feature).HasMaxLength(32);
        subscriptionChange.Property(c => c.Note).HasMaxLength(FacilitySubscription.NoteMaxLength);
        subscriptionChange.Property(c => c.ChangedBy).HasMaxLength(200);
        subscriptionChange.Property(c => c.ValidUntilUtc).HasColumnName("valid_until_utc");
        subscriptionChange.Property(c => c.ChangedAtUtc).HasColumnName("changed_at_utc");
        subscriptionChange.HasOne<Facility>().WithMany().HasForeignKey(c => c.FacilityId).OnDelete(DeleteBehavior.Restrict);
        subscriptionChange.HasIndex(c => new { c.FacilityId, c.ChangedAtUtc });

        modelBuilder.Entity<CourseLayout>()
            .HasOne(l => l.Facility).WithMany(f => f.Layouts)
            .HasForeignKey(l => l.FacilityId).OnDelete(DeleteBehavior.Restrict);

        var revision = modelBuilder.Entity<CourseLayoutRevision>();
        revision.ToTable("course_layout_revision", table =>
            table.HasCheckConstraint("ck_course_layout_revision_interval",
                "valid_from_utc IS NULL OR valid_to_utc IS NULL OR valid_from_utc < valid_to_utc"));
        revision.Property(r => r.ValidFromUtc).HasColumnName("valid_from_utc").UsePropertyAccessMode(PropertyAccessMode.Property);
        revision.Property(r => r.ValidToUtc).HasColumnName("valid_to_utc").UsePropertyAccessMode(PropertyAccessMode.Property);
        revision.HasOne(r => r.CourseLayout).WithMany(l => l.Revisions)
            .HasForeignKey(r => r.CourseLayoutId).OnDelete(DeleteBehavior.Restrict);
        revision.HasIndex(r => new { r.CourseLayoutId, r.ValidFromUtc, r.ValidToUtc });

        var assignment = modelBuilder.Entity<FacilityLayoutAssignment>();
        assignment.ToTable("facility_layout_assignment", table =>
            table.HasCheckConstraint("ck_facility_layout_assignment_interval",
                "valid_from_utc IS NULL OR valid_to_utc IS NULL OR valid_from_utc < valid_to_utc"));
        assignment.Property(a => a.ValidFromUtc).HasColumnName("valid_from_utc").UsePropertyAccessMode(PropertyAccessMode.Property);
        assignment.Property(a => a.ValidToUtc).HasColumnName("valid_to_utc").UsePropertyAccessMode(PropertyAccessMode.Property);
        assignment.HasOne(a => a.CourseLayout).WithMany(l => l.Assignments)
            .HasForeignKey(a => a.CourseLayoutId).OnDelete(DeleteBehavior.Restrict);
        assignment.HasOne<Facility>().WithMany()
            .HasForeignKey(a => a.FacilityId).OnDelete(DeleteBehavior.Restrict);
        assignment.HasIndex(a => new { a.FacilityId, a.ValidFromUtc, a.ValidToUtc });
        assignment.HasIndex(a => new { a.CourseLayoutId, a.ValidFromUtc, a.ValidToUtc });

        var sport = modelBuilder.Entity<FacilitySportAssignment>();
        sport.ToTable("facility_sport_assignment", table =>
            table.HasCheckConstraint("ck_facility_sport_assignment_interval",
                "valid_from_utc IS NULL OR valid_to_utc IS NULL OR valid_from_utc < valid_to_utc"));
        sport.Property(a => a.ValidFromUtc).HasColumnName("valid_from_utc").UsePropertyAccessMode(PropertyAccessMode.Property);
        sport.Property(a => a.ValidToUtc).HasColumnName("valid_to_utc").UsePropertyAccessMode(PropertyAccessMode.Property);
        sport.Property(a => a.Sport).HasConversion<string>().HasMaxLength(32);
        sport.Property(a => a.PrimaryMetric).HasConversion<string>().HasMaxLength(16);
        sport.HasOne<Facility>().WithMany().HasForeignKey(a => a.FacilityId).OnDelete(DeleteBehavior.Restrict);
        sport.HasIndex(a => new { a.FacilityId, a.ValidFromUtc, a.ValidToUtc });

        modelBuilder.Entity<CourseSegment>()
            .HasOne(s => s.Revision).WithMany(r => r.Segments)
            .HasForeignKey(s => s.CourseLayoutRevisionId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CourseSegment>()
            .HasOne(s => s.Start).WithMany().OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CourseSegment>()
            .HasOne(s => s.End).WithMany().OnDelete(DeleteBehavior.Restrict);

        var association = modelBuilder.Entity<CoursePointTimingAssociation>();
        // Explicit names keep the portable CHECK usable in SQLite without naming conventions.
        association.ToTable("course_point_timing_association", table =>
            table.HasCheckConstraint("ck_course_point_timing_association_interval",
                "valid_from_utc IS NULL OR valid_to_utc IS NULL OR valid_from_utc < valid_to_utc"));
        association.Property(a => a.ValidFromUtc).HasColumnName("valid_from_utc")
            .UsePropertyAccessMode(PropertyAccessMode.Property);
        association.Property(a => a.ValidToUtc).HasColumnName("valid_to_utc")
            .UsePropertyAccessMode(PropertyAccessMode.Property);
        association.HasOne(a => a.CoursePoint).WithMany(p => p.TimingAssociations)
            .HasForeignKey(a => a.CoursePointId).OnDelete(DeleteBehavior.Restrict);
        association.HasIndex(a => new { a.CoursePointId, a.ValidFromUtc, a.ValidToUtc });
        association.HasIndex(a => new { a.TimingPointId, a.ValidFromUtc, a.ValidToUtc });

        if (Database.IsNpgsql())
        {
            modelBuilder.HasPostgresExtension("public", "btree_gist");
            // Npgsql uses timestamp with time zone. Do not accept PostgreSQL's explicit +/-infinity
            // timestamp values as finite bounds; only SQL NULL represents an unbounded endpoint.
            association.ToTable("course_point_timing_association", table =>
                table.HasCheckConstraint("ck_course_point_timing_association_finite_bounds",
                    "(valid_from_utc IS NULL OR isfinite(valid_from_utc)) AND " +
                    "(valid_to_utc IS NULL OR isfinite(valid_to_utc))"));
            revision.ToTable("course_layout_revision", table =>
                table.HasCheckConstraint("ck_course_layout_revision_finite_bounds",
                    "(valid_from_utc IS NULL OR isfinite(valid_from_utc)) AND " +
                    "(valid_to_utc IS NULL OR isfinite(valid_to_utc))"));
            assignment.ToTable("facility_layout_assignment", table =>
                table.HasCheckConstraint("ck_facility_layout_assignment_finite_bounds",
                    "(valid_from_utc IS NULL OR isfinite(valid_from_utc)) AND " +
                    "(valid_to_utc IS NULL OR isfinite(valid_to_utc))"));
            sport.ToTable("facility_sport_assignment", table =>
                table.HasCheckConstraint("ck_facility_sport_assignment_finite_bounds",
                    "(valid_from_utc IS NULL OR isfinite(valid_from_utc)) AND " +
                    "(valid_to_utc IS NULL OR isfinite(valid_to_utc))"));
        }

        base.OnModelCreating(modelBuilder);
    }
}

public class FacilityDbContextFactory : IDesignTimeDbContextFactory<FacilityDbContext>
{
    public FacilityDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<FacilityDbContext>();
        optionsBuilder.UseNpgsql(
            "Host=localhost;port=25432;Database=velotime;Username=velotime;Password=velotime",
            options =>
            {
                options.MigrationsHistoryTable("__ef_migrations_history", "ef");
            });
        optionsBuilder.UseSnakeCaseNamingConvention();
        return new FacilityDbContext(optionsBuilder.Options);
    }
}
