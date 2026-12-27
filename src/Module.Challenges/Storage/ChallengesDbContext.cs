using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Model;
using VeloTime.Module.Common;

namespace VeloTime.Module.Challenges.Storage;

/// <summary>
/// The <c>challenges</c> schema: challenges, who takes part, standings, frozen results and trophies. Unlike Statistics
/// rows, results and trophies are written once and kept.
/// </summary>
public sealed class ChallengesDbContext(DbContextOptions<ChallengesDbContext> options) : BaseDbContext(options)
{
    public DbSet<Challenge> Challenges => Set<Challenge>();
    public DbSet<ChallengeFacility> Facilities => Set<ChallengeFacility>();
    public DbSet<ChallengeGoal> Goals => Set<ChallengeGoal>();
    public DbSet<ChallengeParticipant> Participants => Set<ChallengeParticipant>();
    public DbSet<ChallengeTeam> Teams => Set<ChallengeTeam>();
    public DbSet<ChallengeScore> Scores => Set<ChallengeScore>();
    public DbSet<ChallengeResult> Results => Set<ChallengeResult>();
    public DbSet<Trophy> Trophies => Set<Trophy>();
    public DbSet<ChallengeAudit> Audits => Set<ChallengeAudit>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("challenges");

        modelBuilder.Entity<Challenge>(entity =>
        {
            entity.ToTable("challenge", table =>
            {
                table.HasCheckConstraint("ck_challenge_period", "to_utc > from_utc");
                table.HasCheckConstraint("ck_challenge_teams", "(team_rule IS NULL) = (team_maximum_members IS NULL)");
                table.HasCheckConstraint("ck_challenge_final", "(status = 'Final') = (final_at_utc IS NOT NULL)");
            });
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Id).ValueGeneratedNever();
            entity.Property(c => c.EnglishName).HasMaxLength(ChallengeLimits.MaximumNameLength);
            entity.Property(c => c.NorwegianName).HasMaxLength(ChallengeLimits.MaximumNameLength);
            entity.Property(c => c.EnglishDescription).HasMaxLength(ChallengeLimits.MaximumDescriptionLength);
            entity.Property(c => c.NorwegianDescription).HasMaxLength(ChallengeLimits.MaximumDescriptionLength);
            entity.Property(c => c.Sport).HasConversion<string>().HasMaxLength(32);
            entity.Property(c => c.Status).HasConversion<string>().HasMaxLength(16);
            entity.Property(c => c.TimeZone).HasMaxLength(64);
            entity.Property(c => c.ItemName).HasMaxLength(200);
            entity.Property(c => c.HoldReason).HasMaxLength(ChallengeLimits.MaximumReasonLength);
            entity.Property(c => c.StandingsProblem).HasMaxLength(64);
            entity.Property(c => c.UpdatedBy).HasMaxLength(200);
            entity.Property(c => c.Version).IsConcurrencyToken();
            // With a default, because the release before inserts challenges without it.
            entity.Property(c => c.TeamGoals).HasDefaultValueSql("'{}'");
            entity.Ignore(c => c.SettlesAtUtc);
            entity.HasMany(c => c.Facilities).WithOne().HasForeignKey(f => f.ChallengeId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(c => c.Goals).WithOne().HasForeignKey(g => g.ChallengeId).OnDelete(DeleteBehavior.Cascade);
            // The worker takes the challenge that has waited longest.
            entity.HasIndex(c => c.RefreshDueAtUtc).HasDatabaseName("ix_challenge_refresh_due").HasFilter("status = 'Published'");
        });
        modelBuilder.Entity<ChallengeFacility>(entity =>
        {
            entity.ToTable("challenge_facility");
            entity.HasKey(f => new { f.ChallengeId, f.FacilityId });
            entity.Property(f => f.Name).HasMaxLength(200);
            entity.HasIndex(f => f.FacilityId);
        });
        modelBuilder.Entity<ChallengeGoal>(entity =>
        {
            entity.ToTable("challenge_goal");
            entity.HasKey(g => new { g.ChallengeId, g.Level });
        });
        modelBuilder.Entity<ChallengeParticipant>(entity =>
        {
            entity.ToTable("challenge_participant");
            entity.HasKey(p => new { p.ChallengeId, p.UserId });
            entity.HasOne<Challenge>().WithMany().HasForeignKey(p => p.ChallengeId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(p => p.UserId);
            entity.Property(p => p.Id).HasDefaultValueSql("gen_random_uuid()");
            entity.HasIndex(p => p.Id).IsUnique();
            // Only a team of the same challenge. Without an action of its own: a deleted draft takes both with it.
            entity.HasOne<ChallengeTeam>().WithMany().HasForeignKey(p => new { p.ChallengeId, p.TeamId })
                .HasPrincipalKey(t => new { t.ChallengeId, t.Id }).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<ChallengeTeam>(entity =>
        {
            entity.ToTable("challenge_team");
            entity.HasKey(t => t.Id);
            entity.Property(t => t.Id).ValueGeneratedNever();
            entity.Property(t => t.Name).HasMaxLength(ChallengeLimits.MaximumTeamNameLength);
            entity.Property(t => t.NameKey).HasMaxLength(Service.ChallengeRules.MaximumTeamNameKeyLength);
            entity.Property(t => t.InviteToken).HasMaxLength(64);
            entity.HasOne<Challenge>().WithMany().HasForeignKey(t => t.ChallengeId).OnDelete(DeleteBehavior.Cascade);
            entity.Property(t => t.GoalLevel).HasDefaultValue(0);
            entity.HasIndex(t => new { t.ChallengeId, t.NameKey }).IsUnique();
            entity.HasIndex(t => t.InviteToken).IsUnique();
            entity.HasOne<ChallengeTeam>().WithMany().HasForeignKey(t => t.CopiedFromTeamId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<ChallengeScore>(entity => Standing(entity, "challenge_score"));
        modelBuilder.Entity<ChallengeResult>(entity => Standing(entity, "challenge_result"));
        modelBuilder.Entity<Trophy>(entity =>
        {
            entity.ToTable("trophy");
            entity.HasKey(t => t.Id);
            entity.Property(t => t.Id).ValueGeneratedNever();
            entity.Property(t => t.EnglishName).HasMaxLength(ChallengeLimits.MaximumNameLength);
            entity.Property(t => t.NorwegianName).HasMaxLength(ChallengeLimits.MaximumNameLength);
            entity.Property(t => t.TimeZone).HasMaxLength(64);
            entity.Property(t => t.ItemName).HasMaxLength(200);
            entity.Property(t => t.TeamName).HasMaxLength(ChallengeLimits.MaximumTeamNameLength);
            entity.Property(t => t.Artwork).HasMaxLength(64);
            entity.Property(t => t.WithdrawnBy).HasMaxLength(200);
            entity.Property(t => t.WithdrawnReason).HasMaxLength(ChallengeLimits.MaximumReasonLength);
            // A challenge that gave trophies can never be deleted.
            entity.HasOne<Challenge>().WithMany().HasForeignKey(t => t.ChallengeId).OnDelete(DeleteBehavior.Restrict);
            // Finishing twice gives nothing twice.
            entity.HasIndex(t => new { t.ChallengeId, t.UserId, t.Kind }).IsUnique();
            entity.HasIndex(t => new { t.UserId, t.AwardedAtUtc });
            entity.HasIndex(t => t.NoticeDueAtUtc).HasDatabaseName("ix_trophy_notice_due").HasFilter("notice_due_at_utc IS NOT NULL");
        });
        modelBuilder.Entity<ChallengeAudit>(entity =>
        {
            entity.ToTable("challenge_audit");
            entity.HasKey(a => a.Id);
            entity.Property(a => a.Id).UseIdentityByDefaultColumn();
            entity.Property(a => a.Action).HasMaxLength(32);
            entity.Property(a => a.Actor).HasMaxLength(200);
            entity.Property(a => a.Detail).HasMaxLength(ChallengeLimits.MaximumReasonLength);
            entity.HasOne<Challenge>().WithMany().HasForeignKey(a => a.ChallengeId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(a => new { a.ChallengeId, a.Id });
        });
    }

    private static void Standing<T>(EntityTypeBuilder<T> entity, string table) where T : ChallengeStanding
    {
        entity.ToTable(table);
        entity.HasKey(s => new { s.ChallengeId, s.UserId });
        entity.HasOne<Challenge>().WithMany().HasForeignKey(s => s.ChallengeId).OnDelete(DeleteBehavior.Restrict);
        entity.HasIndex(s => new { s.ChallengeId, s.Rank });
        entity.HasIndex(s => s.UserId);
    }
}

public sealed class ChallengesDbContextFactory : IDesignTimeDbContextFactory<ChallengesDbContext>
{
    public ChallengesDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<ChallengesDbContext>()
        .UseSnakeCaseNamingConvention()
        .UseNpgsql("Host=localhost;Database=velotimedb", options => options.MigrationsHistoryTable("__ef_migrations_history", "ef"))
        .Options);
}
