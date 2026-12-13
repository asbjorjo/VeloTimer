using OpenTelemetry.Trace;
using Azure.Messaging.ServiceBus.Administration;
using VeloTime.Module.Common.Azure;
using VeloTime.MessageBus.Topology;

var builder = Host.CreateApplicationBuilder(args);

// The topology file replaces (never merges with) the bundled default topology.
var topologyFile = builder.Configuration[MessageBusTopologyOptions.TopologyFileKey];
builder.Configuration.AddJsonFile(
    string.IsNullOrWhiteSpace(topologyFile)
        ? Path.Combine(AppContext.BaseDirectory, "topology.json")
        : topologyFile,
    optional: false,
    reloadOnChange: false);

builder.AddServiceDefaults();
builder.Services.ConfigureOpenTelemetryTracerProvider(tracer => tracer
    .AddSource(TopologyWorker.ActivitySourceName)
    .AddSource("Azure.Messaging.*"));

builder.Services.Configure<MessageBusTopologyOptions>(
    builder.Configuration.GetSection(MessageBusTopologyOptions.Section));

builder.Services.AddSingleton(_ =>
{
    // The job's Azure identity (Azure Service Bus Data Owner) when configured, docs/azure-workload-identity-plan.md;
    // otherwise a SAS connection string with Manage rights.
    var connection = MessageBusConnection.From(builder.Configuration, MessageBusTopologyOptions.ConnectionStringName);
    if (!connection.IsConfigured)
        throw new InvalidOperationException(
            $"ConnectionStrings:{MessageBusTopologyOptions.ConnectionStringName} or an AzureIdentity with {MessageBusConnection.NamespaceKey} is required; it needs Manage rights on the Service Bus namespace.");
    return connection.CreateAdministrationClient();
});
builder.Services.AddSingleton<IServiceBusTopologyClient, ServiceBusTopologyClient>();
builder.Services.AddSingleton<MessageBusTopologyReconciler>();
builder.Services.AddHostedService<TopologyWorker>();

var host = builder.Build();
host.Run();
