using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Access.Model;
using VeloTime.Module.Common;

namespace VeloTime.Module.Access.Storage;

public sealed class AccessDbContext(DbContextOptions<AccessDbContext> options) : BaseDbContext(options)
{
    public DbSet<AccessGrant> Grants => Set<AccessGrant>();
    public DbSet<AccessInvite> Invites => Set<AccessInvite>();
    public DbSet<PersonalAccessToken> PersonalTokens => Set<PersonalAccessToken>();
    public DbSet<RidingTeam> RidingTeams => Set<RidingTeam>();
    public DbSet<RidingTeamPerson> RidingTeamPeople => Set<RidingTeamPerson>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("access");

        modelBuilder.Entity<AccessGrant>(entity =>
        {
            entity.ToTable("grant");
            entity.HasKey(g => g.Id);
            entity.Property(g => g.Id).ValueGeneratedNever();
            entity.Property(g => g.Role).HasMaxLength(64).UseCollation("C");
            entity.Property(g => g.ObjectType).HasMaxLength(32).UseCollation("C");
            entity.Property(g => g.SubjectName).HasMaxLength(AccessGrantLimits.SubjectNameMaxLength);
            // A user's snapshot reads their live grants; object pages list the grants on one object.
            entity.HasIndex(g => g.SubjectUserId).HasFilter("revoked_at IS NULL");
            entity.HasIndex(g => new { g.ObjectType, g.ObjectId }).HasFilter("revoked_at IS NULL");
            // At most one live grant of a role to a user on an object (platform grants have a null object id).
            entity.HasIndex(g => new { g.SubjectUserId, g.Role, g.ObjectType, g.ObjectId }).IsUnique()
                .HasFilter("revoked_at IS NULL").AreNullsDistinct(false);
        });

        modelBuilder.Entity<AccessInvite>(entity =>
        {
            entity.ToTable("invite");
            entity.HasKey(i => i.Id);
            entity.Property(i => i.Id).ValueGeneratedNever();
            entity.Property(i => i.TokenHash).HasMaxLength(32);
            entity.HasIndex(i => i.TokenHash).IsUnique();
            entity.Property(i => i.Role).HasMaxLength(64).UseCollation("C");
            entity.Property(i => i.ObjectType).HasMaxLength(32).UseCollation("C");
            entity.HasIndex(i => new { i.ObjectType, i.ObjectId });
        });

        modelBuilder.Entity<PersonalAccessToken>(entity =>
        {
            entity.ToTable("personal_token");
            entity.HasKey(t => t.Id);
            entity.Property(t => t.Id).ValueGeneratedNever();
            entity.Property(t => t.Name).HasMaxLength(PersonalTokenLimits.NameMaxLength);
            entity.Property(t => t.SecretHash).HasMaxLength(32);
            entity.Property(t => t.Scopes).HasMaxLength(200).UseCollation("C");
            // The Account list and the per-user limit read a user's tokens.
            entity.HasIndex(t => t.UserId);
        });

        modelBuilder.Entity<RidingTeam>(entity =>
        {
            entity.ToTable("riding_team");
            entity.HasKey(t => t.Id);
            entity.Property(t => t.Id).ValueGeneratedNever();
            entity.Property(t => t.Name).HasMaxLength(RidingTeamLimits.NameMaxLength);
            entity.Property(t => t.RiderLink).HasMaxLength(64).UseCollation("C");
            entity.Property(t => t.CoachLink).HasMaxLength(64).UseCollation("C");
            entity.HasIndex(t => t.RiderLink).IsUnique();
            entity.HasIndex(t => t.CoachLink).IsUnique();
        });

        modelBuilder.Entity<RidingTeamPerson>(entity =>
        {
            entity.ToTable("riding_team_person");
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Id).ValueGeneratedNever();
            entity.Property(p => p.Role).HasMaxLength(16).UseCollation("C");
            entity.Property(p => p.Name).HasMaxLength(AccessGrantLimits.SubjectNameMaxLength);
            entity.HasOne<RidingTeam>().WithMany().HasForeignKey(p => p.TeamId).OnDelete(DeleteBehavior.Cascade);
            // Nobody is in a team twice at once; past stays are kept.
            entity.HasIndex(p => new { p.TeamId, p.UserId }).IsUnique().HasFilter("left_at IS NULL");
            entity.HasIndex(p => p.UserId).HasFilter("left_at IS NULL");
        });
    }
}

public sealed class AccessDbContextFactory : IDesignTimeDbContextFactory<AccessDbContext>
{
    public AccessDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AccessDbContext>();
        options.UseNpgsql(
            Environment.GetEnvironmentVariable("ConnectionStrings__velotimedb")
                ?? "Host=localhost;Port=25432;Database=velotimedb;Username=velotime",
            postgres => postgres.MigrationsHistoryTable("__ef_migrations_history", "ef"));
        options.UseSnakeCaseNamingConvention();
        return new AccessDbContext(options.Options);
    }
}
