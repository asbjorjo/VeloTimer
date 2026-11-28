using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using VeloTime.Agent;
using VeloTime.Agent.Legacy;
using VeloTime.Agent.Replay;

// The VeloTimer v1 migration agent: replays v1 passings into v2 as installation velotimer-v1.
// See docs/legacy-statistics-migration-plan.md.
var builder = Host.CreateApplicationBuilder(args);

builder.ConfigureAgent(agentType: LegacyPassingMapper.AgentType);

builder.Services.Configure<LegacyOptions>(builder.Configuration.GetSection(LegacyOptions.Section));

var legacyConnection = builder.Configuration.GetConnectionString(LegacyOptions.ConnectionName);
if (string.IsNullOrWhiteSpace(legacyConnection))
    throw new InvalidOperationException($"ConnectionStrings:{LegacyOptions.ConnectionName} (the VeloTimer v1 database) is not set.");
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(legacyConnection));
builder.Services.AddSingleton<ILegacyPassingStore, NpgsqlLegacyPassingStore>();
builder.Services.AddSingleton<LegacyPassingSource>();
builder.Services.AddSingleton<IPassingReplaySource>(provider => provider.GetRequiredService<LegacyPassingSource>());
builder.Services.AddHostedService<LegacyStartupWorker>();

// Applies the agent store migrations before starting.
await builder.RunAgent();
