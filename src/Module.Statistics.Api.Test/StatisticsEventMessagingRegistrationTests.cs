using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;
using IMasterMessageBus = SlimMessageBus.Host.IMasterMessageBus;
using VeloTime.Module.Statistics.Messaging;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>
/// <see cref="MessagingExtensions.AddStatisticsEventMessaging"/>: the outbox publisher with a message bus, a disabled
/// publisher (and a startup warning) without one, so the API starts either way.
/// </summary>
public sealed class StatisticsEventMessagingRegistrationTests
{
    [Fact]
    public void With_a_message_bus_events_go_through_the_statistics_outbox()
    {
        var services = Register(new Dictionary<string, string?>
        {
            ["ConnectionStrings:MessageBus"] = "Endpoint=sb://localhost/;SharedAccessKeyName=test;SharedAccessKey=test"
        });

        var publisher = Assert.Single(services, d => d.ServiceType == typeof(IStatisticsEventPublisher));
        Assert.Equal("StatisticsEventPublisher", publisher.ImplementationType?.Name);
        Assert.Contains(services, d => d.ServiceType == typeof(IMasterMessageBus));
        Assert.Contains(services, d => d.ImplementationType == typeof(StatisticsEventsOutboxStartup));
        Assert.DoesNotContain(services, d => d.ImplementationType == typeof(StatisticsEventsDisabledWarning));
    }

    [Fact]
    public void Without_a_message_bus_events_are_skipped_and_no_bus_is_registered()
    {
        var services = Register(new Dictionary<string, string?>());

        var publisher = Assert.Single(services, d => d.ServiceType == typeof(IStatisticsEventPublisher));
        Assert.Equal(typeof(DisabledStatisticsEventPublisher), publisher.ImplementationType);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IMasterMessageBus));
        Assert.DoesNotContain(services, d => d.ImplementationType == typeof(StatisticsEventsOutboxStartup));
        Assert.Contains(services, d => d.ImplementationType == typeof(StatisticsEventsDisabledWarning));
    }

    private static IServiceCollection Register(Dictionary<string, string?> settings)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(settings);
        builder.AddStatisticsEventMessaging();
        return builder.Services;
    }
}
