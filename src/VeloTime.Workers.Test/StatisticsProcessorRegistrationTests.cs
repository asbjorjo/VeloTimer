using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SlimMessageBus;
using SlimMessageBus.Host.AzureServiceBus;
using MessageBusBase = SlimMessageBus.Host.MessageBusBase;
using IMasterMessageBus = SlimMessageBus.Host.IMasterMessageBus;
using VeloTime.Module.Statistics.Handlers;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Timing.Interface.Messages;

namespace VeloTime.Workers.Test;

public sealed class StatisticsProcessorRegistrationTests
{
    [Fact]
    public async Task TimingSubscriptionRegistersBothContractsAndOwnershipDependencies()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["ConnectionStrings:MessageBus"] =
            "Endpoint=sb://localhost/;SharedAccessKeyName=test;SharedAccessKey=dGVzdA==";
        builder.Configuration["ConnectionStrings:keycloak"] = "https://identity.test.invalid/realms/velotime";
        builder.Configuration["ConnectionStrings:velotimedb"] = "Host=localhost;Database=statistics;Username=test;Password=test";
        builder.Configuration["ConnectionStrings:cache"] = "localhost:6379";
        var startup = typeof(TransponderOwnershipChangedHandler).Assembly.GetType("StartupExtensions")!;
        startup.GetMethod("AddServices", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [builder]);
        await using var provider = builder.Services.BuildServiceProvider();
        var bus = Assert.IsAssignableFrom<MessageBusBase>(provider.GetRequiredService<IMasterMessageBus>());
        var timingConsumers = bus.Settings.Consumers.Where(consumer => consumer.Path == "velotime-timing").ToList();
        // Phase 2 of the replay-safe plan: passing facts and ownership changes share the Timing subscription.
        Assert.Single(timingConsumers, consumer => consumer.MessageType == typeof(PassingRecordedV1) &&
            consumer.ConsumerType == typeof(PassingRecordedHandler));
        // Statistics no longer messages itself (SampleComplete/EntryCreated were removed).
        // Threshold revalidation folded into the recompute worker (Phase 4), so nothing consumes the Statistics topic.
        Assert.DoesNotContain(bus.Settings.Consumers, consumer => consumer.Path == "velotime-statistics");
        Assert.Single(timingConsumers, consumer => consumer.MessageType == typeof(InstallationFacilityChangedV1) &&
            consumer.ConsumerType == typeof(InstallationFacilityChangedHandler));
        Assert.Contains(builder.Services, descriptor => descriptor.ServiceType == typeof(StatisticsRecomputeService));
        Assert.Single(timingConsumers, consumer => consumer.MessageType == typeof(TransponderOwnershipChanged) &&
            consumer.ConsumerType == typeof(TransponderOwnershipChangedHandler));
        Assert.Contains(builder.Services, descriptor => descriptor.ServiceType == typeof(ITransponderOwnershipReader) &&
            descriptor.ImplementationType == typeof(TransponderOwnershipReader));
        Assert.Contains(builder.Services, descriptor => descriptor.ServiceType == typeof(StatisticsOwnershipService));
    }

    [Fact]
    public async Task IdentityConfigurationBuildsServiceBusClientsThroughTheFactories()
    {
        var tokenPath = Path.GetTempFileName();
        try
        {
            var builder = Host.CreateApplicationBuilder();
            // No SAS connection string: the namespace stands in for it, so the default factory (which parses a
            // connection string) would throw while the bus is built.
            builder.Configuration["MessageBus:FullyQualifiedNamespace"] = "velotime-test.servicebus.windows.net";
            builder.Configuration["AzureIdentity:TenantId"] = "tenant";
            builder.Configuration["AzureIdentity:ClientId"] = "managed-identity";
            builder.Configuration["AzureIdentity:KeycloakClientId"] = "velotime.azure.statistics-processor";
            builder.Configuration["AzureIdentity:TokenPath"] = tokenPath;
            builder.Configuration["ConnectionStrings:keycloak"] = "https://identity.test.invalid/realms/velotime";
            builder.Configuration["ConnectionStrings:velotimedb"] = "Host=localhost;Database=statistics;Username=test;Password=test";
            builder.Configuration["ConnectionStrings:cache"] = "localhost:6379";
            var startup = typeof(TransponderOwnershipChangedHandler).Assembly.GetType("StartupExtensions")!;
            startup.GetMethod("AddServices", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [builder]);
            await using var provider = builder.Services.BuildServiceProvider();

            var bus = Assert.IsType<ServiceBusMessageBus>(provider.GetRequiredService<IMasterMessageBus>());
            var settings = bus.ProviderSettings;
            Assert.Equal("velotime-test.servicebus.windows.net", settings.ConnectionString);
            await using var client = settings.ClientFactory(provider, settings);
            Assert.Equal("velotime-test.servicebus.windows.net", client.FullyQualifiedNamespace);
            Assert.NotNull(settings.AdminClientFactory(provider, settings));
        }
        finally
        {
            File.Delete(tokenPath);
        }
    }
}
