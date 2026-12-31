using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using VeloTime.Module.Common;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Model;

namespace VeloTime.Module.Notifications.Storage;

public sealed class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options)
    : BaseDbContext(options)
{
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationHide> Hides => Set<NotificationHide>();
    public DbSet<BugReport> BugReports => Set<BugReport>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("notifications");

        modelBuilder.Entity<Notification>(entity =>
        {
            entity.ToTable("notice");
            entity.HasKey(n => n.Id);
            entity.Property(n => n.Id).ValueGeneratedNever();
            entity.Property(n => n.Version).IsConcurrencyToken();
            entity.Property(n => n.EnglishTitle).HasMaxLength(NotificationLimits.MaximumTitleLength);
            entity.Property(n => n.EnglishBody).HasMaxLength(NotificationLimits.MaximumBodyLength);
            entity.Property(n => n.NorwegianBokmalTitle).HasMaxLength(NotificationLimits.MaximumTitleLength);
            entity.Property(n => n.NorwegianBokmalBody).HasMaxLength(NotificationLimits.MaximumBodyLength);
            entity.Property(n => n.Severity).HasConversion<string>().HasMaxLength(16);
            entity.Property(n => n.AudienceKind).HasConversion<string>().HasMaxLength(16);
            entity.Property(n => n.AudienceRole).UseCollation("C");
            entity.Property(n => n.RecipientIssuer).UseCollation("C");
            entity.Property(n => n.RecipientSubject).UseCollation("C");
            entity.HasIndex(n => new { n.StartsAtUtc, n.EndsAtUtc });
            entity.HasIndex(n => n.FacilityId);
            entity.HasMany(n => n.Hides).WithOne().HasForeignKey(h => h.NotificationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<NotificationHide>(entity =>
        {
            entity.ToTable("notice_hide");
            entity.HasKey(h => new { h.Issuer, h.Subject, h.NotificationId });
            entity.Property(h => h.Issuer).UseCollation("C");
            entity.Property(h => h.Subject).UseCollation("C");
            entity.Property(h => h.Option).HasConversion<string>().HasMaxLength(16);
            entity.HasIndex(h => h.NotificationId);
        });

        modelBuilder.Entity<BugReport>(entity =>
        {
            entity.ToTable("bug_report");
            entity.HasKey(r => r.Id);
            entity.Property(r => r.Id).ValueGeneratedNever();
            entity.Property(r => r.ReporterIssuer).UseCollation("C");
            entity.Property(r => r.ReporterSubject).UseCollation("C");
            entity.Property(r => r.ReporterName).HasMaxLength(BugReportLimits.MaximumReporterNameLength);
            entity.Property(r => r.Feature).HasMaxLength(BugReportLimits.MaximumFeatureLength);
            entity.Property(r => r.Page).HasMaxLength(BugReportLimits.MaximumPageLength);
            entity.Property(r => r.Version).HasMaxLength(BugReportLimits.MaximumVersionLength);
            entity.Property(r => r.Language).HasMaxLength(BugReportLimits.MaximumLanguageLength);
            entity.Property(r => r.Browser).HasMaxLength(BugReportLimits.MaximumBrowserLength);
            entity.Property(r => r.WhatHappened).HasMaxLength(BugReportLimits.MaximumWhatHappenedLength);
            entity.Property(r => r.Steps).HasMaxLength(BugReportLimits.MaximumStepsLength);
            entity.HasIndex(r => r.CreatedAtUtc);
        });
    }
}

public sealed class NotificationsDbContextFactory : IDesignTimeDbContextFactory<NotificationsDbContext>
{
    public NotificationsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<NotificationsDbContext>();
        options.UseNpgsql(
            Environment.GetEnvironmentVariable("ConnectionStrings__velotimedb")
                ?? "Host=localhost;Port=25432;Database=velotimedb;Username=velotime",
            postgres => postgres.MigrationsHistoryTable("__ef_migrations_history", "ef"));
        options.UseSnakeCaseNamingConvention();
        return new NotificationsDbContext(options.Options);
    }
}
