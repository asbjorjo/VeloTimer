using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NetTopologySuite;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.Internal;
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

    /// <summary>
    /// Outlines and pins are PostGIS geography on PostgreSQL. Whoever configured the context (hosting, migrations, tests),
    /// the NetTopologySuite plugin is added here so every Npgsql FacilityDbContext can read and write them.
    /// </summary>
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (optionsBuilder.Options.FindExtension<NpgsqlOptionsExtension>() is not null
            && optionsBuilder.Options.FindExtension<NpgsqlNetTopologySuiteOptionsExtension>() is null)
            optionsBuilder.UseNpgsql(options => options.UseNetTopologySuite());
        base.OnConfiguring(optionsBuilder);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("facility");

        modelBuilder.Entity<Facility>().Property(facility => facility.TimeZone).HasMaxLength(FacilityTimeZone.MaximumLength);
        // Atmospheric conditions (docs/atmospheric-conditions-plan.md); the migration makes existing facilities indoor halls.
        modelBuilder.Entity<Facility>().Property(facility => facility.Environment).HasConversion<string>().HasMaxLength(16);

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

        var layout = modelBuilder.Entity<CourseLayout>();
        layout.HasOne(l => l.Facility).WithMany(f => f.Layouts)
            .HasForeignKey(l => l.FacilityId).OnDelete(DeleteBehavior.Restrict);
        var outlineSource = layout.Property(l => l.OutlineSource).HasConversion(OutlineSourceConverter);
        var outline = layout.Property(l => l.Outline);
        var location = modelBuilder.Entity<Facility>().Property(f => f.Location);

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
            // Map outlines and pins (docs/track-map-plan.md); geography measures in metres on the ellipsoid. The
            // NetTopologySuite plugin declares postgis without a schema; btree_gist below has none either, because the
            // snapshot writer drops a mixed schema and then reports a pending change.
            outline.HasColumnType("geography (LineString, 4326)");
            outlineSource.HasColumnType("jsonb");
            location.HasColumnType("geography (Point, 4326)");
            layout.ToTable("course_layout", table =>
                table.HasCheckConstraint("ck_course_layout_outline",
                    $"outline IS NULL OR (ST_NPoints(outline::geometry) BETWEEN {LayoutGeometryLimits.Minimum} AND {LayoutGeometryLimits.Maximum} " +
                    "AND ST_IsValid(outline::geometry))"));
            modelBuilder.HasPostgresExtension("btree_gist");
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

        else
        {
            // SQLite test hosts have no spatial types: keep the same values as WKT text.
            outline.HasConversion(new ValueConverter<LineString?, string?>(value => Wkt(value), text => Geometry<LineString>(text)));
            location.HasConversion(new ValueConverter<Point?, string?>(value => Wkt(value), text => Geometry<Point>(text)));
        }

        base.OnModelCreating(modelBuilder);
    }

    private static readonly ValueConverter<CourseLayoutOutlineSource?, string?> OutlineSourceConverter = new(
        value => value == null ? null : JsonSerializer.Serialize(value, JsonSerializerOptions.Web),
        json => json == null ? null : JsonSerializer.Deserialize<CourseLayoutOutlineSource>(json, JsonSerializerOptions.Web));

    private static string? Wkt(Geometry? geometry) => geometry?.AsText();

    private static T? Geometry<T>(string? text) where T : Geometry =>
        text is null ? null : (T)new WKTReader(new NtsGeometryServices(PrecisionModel.Floating.Value, 4326)).Read(text);
}

internal static class LayoutGeometryLimits
{
    public const int Minimum = VeloTime.Module.Facilities.Interface.Course.LayoutGeometry.MinimumVertices;
    public const int Maximum = VeloTime.Module.Facilities.Interface.Course.LayoutGeometry.MaximumVertices;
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
