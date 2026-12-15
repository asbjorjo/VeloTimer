using Duende.AccessTokenManagement;
using OpenTelemetry.Trace;
using SlimMessageBus.Host;
using SlimMessageBus.Host.AzureServiceBus;
using SlimMessageBus.Host.Serialization.SystemTextJson;
using VeloTime.Module.Common.Azure;
using VeloTime.Module.Common.Operations;
using VeloTime.Module.Export.Service;
using VeloTime.Module.Statistics.Interface.Messages;

namespace VeloTime.Module.Export.Api;

/// <summary>
/// Auto-export (docs/session-export-plan.md, phase 3): consumes <see cref="RidingSessionChangedV1"/> from the
/// <c>velotime-statistics</c> topic and reads closed sessions from Statistics with the Export service client. Only when
/// the message bus is configured; without it riders can still send sessions by hand.
/// </summary>
public static class MessagingExtensions
{
    public const string Topic = "velotime-statistics";
    public const string Subscription = "export";
    public const string ClientName = "velotime.export.api";

    public static IHostApplicationBuilder AddExportAutoExport(this IHostApplicationBuilder builder)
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
            mbb.Consume<RidingSessionChangedV1>(x => x
                .Topic(Topic)
                .SubscriptionName(Subscription)
                .SubscriptionSqlFilter($"MessageName = '{nameof(RidingSessionChangedV1)}'")
                .WithConsumer<RidingSessionChangedHandler>()
                .Instances(1));
        });

        builder.AddModuleIdentity(ClientName);
        builder.Services.AddStatisticsClient()
            .AddDefaultAccessTokenResiliency()
            .AddClientCredentialsTokenHandler(ClientCredentialsClientName.Parse(ClientName));
        builder.Services.AddFacilitiesClient()
            .AddDefaultAccessTokenResiliency()
            .AddClientCredentialsTokenHandler(ClientCredentialsClientName.Parse(ClientName));
        builder.Services.AddNotificationsClient()
            .AddDefaultAccessTokenResiliency()
            .AddClientCredentialsTokenHandler(ClientCredentialsClientName.Parse(ClientName));
        builder.Services.AddScoped<IExportSessionSource, StatisticsExportSessionSource>();
        builder.Services.AddScoped<IExportNoticeSender, NotificationsExportNoticeSender>();
        builder.AddModuleExportAutoExport();
        builder.AddDeadLetterMonitor(new DeadLetterSubscription(Topic, Subscription));
        return builder;
    }
}
