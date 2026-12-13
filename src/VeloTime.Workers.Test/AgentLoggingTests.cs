using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VeloTime.Agent;

namespace VeloTime.Workers.Test;

public class AgentLoggingTests
{
    private static ILoggerFactory Loggers(Dictionary<string, string?>? configuration = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["VELOTIME_AGENT"] = "agent-a",
            ["ConnectionStrings:AgentDb"] = "Host=localhost;Database=agent;Username=test;Password=test",
            ["ConnectionStrings:MessageBus"] = "Endpoint=sb://localhost/;SharedAccessKeyName=test;SharedAccessKey=dGVzdA==",
            ["Agent:Replay:AgentStoreEnabled"] = "false",
            ["Logging:LogLevel:Default"] = "Information"
        });
        if (configuration is not null) builder.Configuration.AddInMemoryCollection(configuration);
        builder.ConfigureAgent(agentType: "Test");
        return builder.Services.BuildServiceProvider().GetRequiredService<ILoggerFactory>();
    }

    [Theory]
    [InlineData("Microsoft.EntityFrameworkCore.Database.Command")]
    [InlineData("System.Net.Http.HttpClient.AgentEnrollmentClient.LogicalHandler")]
    [InlineData("Azure.Messaging.ServiceBus")]
    [InlineData("SlimMessageBus.Host.Outbox.Services.OutboxSendingTask")]
    [InlineData("Npgsql.Command")]
    [InlineData("Polly")]
    public void ThirdPartyCategoriesLogWarningsOnly(string category)
    {
        var logger = Loggers().CreateLogger(category);

        Assert.False(logger.IsEnabled(LogLevel.Information));
        Assert.True(logger.IsEnabled(LogLevel.Warning));
    }

    [Theory]
    [InlineData("VeloTime.Agent.Service.MessagingService")]
    [InlineData("Microsoft.Hosting.Lifetime")]
    public void AgentAndLifetimeCategoriesKeepInformation(string category)
    {
        var logger = Loggers().CreateLogger(category);

        Assert.True(logger.IsEnabled(LogLevel.Information));
        Assert.False(logger.IsEnabled(LogLevel.Debug));
    }

    [Fact]
    public void ConfigurationForTheSameCategoryWins()
    {
        var loggers = Loggers(new() { ["Logging:LogLevel:Microsoft"] = "Information" });

        Assert.True(loggers.CreateLogger("Microsoft.EntityFrameworkCore.Database.Command").IsEnabled(LogLevel.Information));
    }

    [Fact]
    public void ConfigurationForANarrowerCategoryWins()
    {
        var loggers = Loggers(new() { ["Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command"] = "Debug" });

        Assert.True(loggers.CreateLogger("Microsoft.EntityFrameworkCore.Database.Command").IsEnabled(LogLevel.Debug));
        Assert.False(loggers.CreateLogger("Microsoft.EntityFrameworkCore.Update").IsEnabled(LogLevel.Information));
    }
}
