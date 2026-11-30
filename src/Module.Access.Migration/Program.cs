using VeloTime.Module.Common;
using VeloTime.Module.Access.Storage;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddHostedService<MigrationWorker<AccessDbContext>>();
builder.AddModuleStorage<AccessDbContext>(connectionName: "velotimedb");

var host = builder.Build();
host.Run();
