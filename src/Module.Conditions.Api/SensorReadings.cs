using OpenTelemetry.Trace;
using SlimMessageBus;
using SlimMessageBus.Host;
using SlimMessageBus.Host.AzureServiceBus;
using SlimMessageBus.Host.Serialization.SystemTextJson;
using VeloTime.Module.Common.Azure;
using VeloTime.Module.Common.Operations;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Sensors;
using VeloTime.Module.Timing.Interface.Messages;

namespace VeloTime.Module.Conditions.Api;

/// <summary>
/// Facility sensors (docs/atmospheric-conditions-plan.md, phase 4): consumes <see cref="FacilityAtmosphericReadingV1"/>
/// from <c>velotime-timing</c> (subscription <c>conditions</c>) and rolls sensor readings older than 30 days up to hourly
/// means. Only when the message bus is configured; without it Conditions works from MET alone.
/// </summary>
public static class SensorReadingsExtensions
{
    public const string Topic = "velotime-timing";
    public const string Subscription = "conditions";

    public static IHostApplicationBuilder AddConditionsSensorReadings(this IHostApplicationBuilder builder)
    {
        var bus = MessageBusConnection.From(builder.Configuration);
        if (!bus.IsConfigured) return builder;

        builder.Services.ConfigureOpenTelemetryTracerProvider(tracer => tracer.AddSource("Azure.Messaging.*"));
        builder.Services.AddSlimMessageBus(mbb =>
        {
            mbb.WithProviderServiceBus(options =>
            {
                options.UseConnection(bus);
                // Owned by the VeloTime.MessageBus.Topology deployment job.
                options.TopologyProvisioning.Enabled = false;
            });
            mbb.AddJsonSerializer();
            mbb.Consume<FacilityAtmosphericReadingV1>(x => x
                .Topic(Topic)
                .SubscriptionName(Subscription)
                .SubscriptionSqlFilter($"MessageName = '{nameof(FacilityAtmosphericReadingV1)}'")
                .WithConsumer<FacilityAtmosphericReadingHandler>()
                .Instances(2));
        });
        builder.Services.AddScoped<FacilityAtmosphericReadingHandler>();
        builder.Services.AddHostedService<SensorRollupWorker>();
        builder.AddDeadLetterMonitor(new DeadLetterSubscription(Topic, Subscription));
        return builder;
    }
}

/// <summary>Stores a forwarded sensor reading; readings with an unknown placement count as indoor.</summary>
public sealed class FacilityAtmosphericReadingHandler(SensorReadingStore store) : IConsumer<FacilityAtmosphericReadingV1>
{
    public Task OnHandle(FacilityAtmosphericReadingV1 message, CancellationToken cancellationToken) =>
        store.StoreAsync(new SensorReading(message.FacilityId, message.InstallationId, message.SensorId,
            Enum.TryParse<ConditionsEnvironment>(message.Placement, ignoreCase: false, out var placement) ? placement : ConditionsEnvironment.Indoor,
            new DateTimeOffset(DateTime.SpecifyKind(message.Time, DateTimeKind.Utc)),
            message.Temperature, message.RelativeHumidity, message.Pressure), cancellationToken);
}

/// <summary>Runs <see cref="SensorRollup"/> hourly.</summary>
internal sealed class SensorRollupWorker(IServiceScopeFactory scopes, ILogger<SensorRollupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(Random.Shared.Next(1, 10)), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var replaced = await scope.ServiceProvider.GetRequiredService<SensorRollup>().RunAsync(stoppingToken);
                if (replaced > 0) logger.LogInformation("Rolled {Count} sensor readings up to hourly means.", replaced);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Rolling up sensor readings failed; trying again in an hour.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
