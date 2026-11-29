using VeloTime.Module.Common;
using VeloTime.Module.Displays.Storage;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddHostedService<MigrationWorker<DisplaysDbContext>>();
builder.AddModuleStorage<DisplaysDbContext>(connectionName: "velotimedb");

var host = builder.Build();
host.Run();
