using VeloTime.Module.Common;
using VeloTime.Module.Conditions.Storage;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddHostedService<MigrationWorker<ConditionsDbContext>>();
builder.AddModuleStorage<ConditionsDbContext>(connectionName: "velotimedb");

var host = builder.Build();
host.Run();
