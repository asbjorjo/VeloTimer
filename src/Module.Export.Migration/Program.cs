using VeloTime.Module.Common;
using VeloTime.Module.Export.Storage;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddHostedService<MigrationWorker<ExportDbContext>>();
builder.AddModuleStorage<ExportDbContext>(connectionName: "velotimedb");

var host = builder.Build();
host.Run();
