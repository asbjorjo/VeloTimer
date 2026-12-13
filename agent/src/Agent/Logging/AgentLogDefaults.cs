using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace VeloTime.Agent.Logging;

/// <summary>
/// Default log levels for agents. Third-party libraries log at <see cref="LogLevel.Warning"/> (EF Core otherwise logs
/// every command, and agents save on every passing); VeloTime categories keep the configured default. The rules go to
/// the front of <see cref="LoggerFilterOptions.Rules"/>, so a rule from the agent's own configuration
/// (<c>Logging:LogLevel:&lt;category&gt;</c>, or <c>Logging__LogLevel__&lt;category&gt;</c> in the environment) for
/// the same category wins.
/// </summary>
internal static class AgentLogDefaults
{
    internal static readonly IReadOnlyList<(string Category, LogLevel Level)> Levels =
    [
        ("Microsoft", LogLevel.Warning),
        ("Microsoft.Hosting.Lifetime", LogLevel.Information),
        ("System", LogLevel.Warning),
        ("Azure", LogLevel.Warning),
        ("Npgsql", LogLevel.Warning),
        ("SlimMessageBus", LogLevel.Warning),
        ("Polly", LogLevel.Warning),
    ];

    internal static IServiceCollection AddAgentLogDefaults(this IServiceCollection services) =>
        services.Configure<LoggerFilterOptions>(options =>
        {
            for (var i = 0; i < Levels.Count; i++)
                options.Rules.Insert(i, new LoggerFilterRule(providerName: null, Levels[i].Category, Levels[i].Level, filter: null));
        });
}
