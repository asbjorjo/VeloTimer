using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using VeloTime.Agent;
using Microsoft.Extensions.Configuration;
using VeloTime.Agent.Dummy;
using VeloTime.Agent.Replay;

var builder = Host.CreateApplicationBuilder(args);

// Configure core agent services
builder.ConfigureAgent(agentType: "Dummy");


// Add services for specific system. Dummy:Profile picks the cycling velodrome (default) or the skating oval.
// Both are set in Admin once the dummy runs enrolled; locally (static mode) they come from appsettings or the environment.
builder.AddAgentSettings<DummyOptions>("dummy", DummyOptions.Section);
builder.AddAgentSettings<DummyReplaySourceOptions>("dummy", DummyReplaySourceOptions.Section, group: "replaySource");
builder.Services.AddHostedService<DummyWorker>();

// Optional fake timing source, so Source replays can be tried locally.
var replaySource = builder.Configuration.GetSection(DummyReplaySourceOptions.Section);
if (replaySource.GetValue<bool>(nameof(DummyReplaySourceOptions.Enabled)))
    builder.Services.AddSingleton<IPassingReplaySource, DummyReplaySource>();

// Applies the agent store migrations before starting.
await builder.RunAgent();