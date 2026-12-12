using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
using VeloTime.Agent;
using VeloTime.Agent.Legacy;
using VeloTime.Agent.Replay;

// The VeloTimer v1 migration agent: replays v1 passings into v2 as installation velotimer-v1.
// See docs/legacy-statistics-migration-plan.md.
var builder = Host.CreateApplicationBuilder(args);

// Defaults for a bulk, database-backed source, kept in code rather than appsettings.json (which would collide with
// other agents' files in test output). Inserted first, so appsettings, environment and command line still win.
builder.Configuration.Sources.Insert(0, new MemoryConfigurationSource { InitialData = LegacyDefaults.Settings });

builder.ConfigureAgent(agentType: LegacyPassingMapper.AgentType);

builder.AddAgentSettings<LegacyOptions>("legacy", LegacyOptions.Section);

// The v1 database is opened on first use, once the configuration has arrived: a new agent waits for it in Admin
// instead of failing at start-up.
builder.Services.AddSingleton<ILegacyPassingStore>(provider => new NpgsqlLegacyPassingStore(() =>
{
    var connection = provider.GetRequiredService<IOptions<LegacyOptions>>().Value.ConnectionString;
    if (string.IsNullOrWhiteSpace(connection)) connection = builder.Configuration.GetConnectionString(LegacyOptions.ConnectionName);
    if (string.IsNullOrWhiteSpace(connection))
        throw new InvalidOperationException(
            $"The VeloTimer v1 database is not set: set legacy.connectionString in Admin, or ConnectionStrings:{LegacyOptions.ConnectionName} locally.");
    return NpgsqlDataSource.Create(connection);
}));
builder.Services.AddSingleton<LegacyPassingSource>();
builder.Services.AddSingleton<IPassingReplaySource>(provider => provider.GetRequiredService<LegacyPassingSource>());
builder.Services.AddHostedService<LegacyStartupWorker>();

// Applies the agent store migrations before starting.
await builder.RunAgent();
