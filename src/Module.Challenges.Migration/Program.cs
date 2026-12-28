using VeloTime.Module.Common;
using VeloTime.Module.Challenges.Storage;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddHostedService<MigrationWorker<ChallengesDbContext>>();
builder.AddModuleStorage<ChallengesDbContext>(connectionName: "velotimedb");

var host = builder.Build();
host.Run();
