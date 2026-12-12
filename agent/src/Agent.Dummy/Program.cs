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
builder.Services.Configure<DummyOptions>(builder.Configuration.GetSection(DummyOptions.Section));
builder.Services.AddHostedService<DummyWorker>();

// Optional fake timing source, so Source replays can be tried locally.
var replaySource = builder.Configuration.GetSection(DummyReplaySourceOptions.Section);
builder.Services.Configure<DummyReplaySourceOptions>(replaySource);
if (replaySource.GetValue<bool>(nameof(DummyReplaySourceOptions.Enabled)))
    builder.Services.AddSingleton<IPassingReplaySource, DummyReplaySource>();

// Applies the agent store migrations before starting.
await builder.RunAgent();