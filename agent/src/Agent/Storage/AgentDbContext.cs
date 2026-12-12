using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Options;
using VeloTime.Agent.Configuration;
using VeloTime.Agent.Enrollment;
using VeloTime.Agent.Model;

namespace VeloTime.Agent.Storage;

public class AgentDbContext : DbContext
{
    public AgentDbContext(DbContextOptions<AgentDbContext> options) : base(options)
    {
    }

    public DbSet<AgentIdentity> Identities => Set<AgentIdentity>();
    public DbSet<AgentConfigurationCacheEntry> ConfigurationCache => Set<AgentConfigurationCacheEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("agent");

        modelBuilder.Entity<AgentIdentity>(e =>
        {
            e.ToTable("identity", t => t.HasCheckConstraint("ck_identity_single_row", "id = 1"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.AgentId).HasMaxLength(50);
            e.Property(x => x.AgentSecret).HasMaxLength(128);
            e.Property(x => x.EnrollmentCodeHash).HasMaxLength(64);
            e.Property(x => x.ApiUrl).HasMaxLength(2048);
            e.Property(x => x.FullyQualifiedNamespace).HasMaxLength(256);
            e.Property(x => x.AgentTopic).HasMaxLength(260);
            e.Property(x => x.ControlTopic).HasMaxLength(260);
            e.Property(x => x.ControlSubscription).HasMaxLength(50);
        });

        modelBuilder.Entity<AgentConfigurationCacheEntry>(e =>
        {
            e.ToTable("configuration", t => t.HasCheckConstraint("ck_configuration_single_row", "id = 1"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<Passing>(e =>
        {
            e.HasKey(x => x.Id);
            // AgentStore replays read passings by time range.
            e.HasIndex(x => new { x.Time, x.Id });
        });
        modelBuilder.Entity<ReplayRequest>(e =>
        {
            e.ToTable("replay_request");
            e.HasKey(x => x.RequestId);
            e.Property(x => x.LoopIds).HasConversion(
                ids => string.Join('\n', ids),
                text => text.Length == 0 ? new List<string>() : text.Split('\n', StringSplitOptions.None).ToList(),
                new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<List<string>>(
                    (a, b) => a!.SequenceEqual(b!), ids => string.Join('\n', ids).GetHashCode(), ids => ids.ToList()));
            e.Property(x => x.RejectReasons).HasConversion(
                reasons => System.Text.Json.JsonSerializer.Serialize(reasons, (System.Text.Json.JsonSerializerOptions?)null),
                text => string.IsNullOrEmpty(text)
                    ? new Dictionary<string, int>(StringComparer.Ordinal)
                    : new Dictionary<string, int>(System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, int>>(text, (System.Text.Json.JsonSerializerOptions?)null)!, StringComparer.Ordinal),
                new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<Dictionary<string, int>>(
                    (a, b) => a!.Count == b!.Count && !a.Except(b).Any(),
                    reasons => reasons.Count,
                    reasons => new Dictionary<string, int>(reasons, StringComparer.Ordinal)))
                .IsRequired();
            e.Property(x => x.Mode).HasMaxLength(32);
            e.Property(x => x.State).HasMaxLength(32);
            e.Ignore(x => x.IsFinished);
            e.HasIndex(x => x.State);
        });
    }
}

public class AgentDbContextFactory : IDesignTimeDbContextFactory<AgentDbContext>
{
    public AgentDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<AgentDbContext>();
        optionsBuilder.UseNpgsql("Host=localhost;port=25432;Database=velotime;Username=velotime;Password=velotime",
                x => { x.MigrationsHistoryTable("__Migrations", "agent"); }
                );
        optionsBuilder.UseSnakeCaseNamingConvention();
        return new AgentDbContext(optionsBuilder.Options);
    }
}
