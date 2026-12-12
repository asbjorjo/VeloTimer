using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VeloTime.Agent.Capabilities;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Interface.Messages.Events;
using VeloTime.Agent.Storage;

namespace VeloTime.Agent.Replay;

/// <summary>
/// Advertises <c>AgentStore</c> passing replays over <c>agent.passing</c>, from the oldest stored passing, up to
/// <see cref="ReplayOptions.AgentStoreMaxRange"/> per request, with a loop filter.
/// </summary>
public sealed class AgentStoreReplayCapabilityProvider : IAgentCapabilityProvider, IDisposable
{
    private readonly IDbContextFactory<AgentDbContext> contexts;
    private readonly IOptionsMonitor<ReplayOptions> options;
    private readonly IDisposable? subscription;
    private (bool Enabled, TimeSpan MaxRange) advertised;

    public AgentStoreReplayCapabilityProvider(IDbContextFactory<AgentDbContext> contexts, IOptionsMonitor<ReplayOptions> options)
    {
        this.contexts = contexts;
        this.options = options;
        advertised = (options.CurrentValue.AgentStoreEnabled, options.CurrentValue.AgentStoreMaxRange);
        // A new configuration can turn the mode on or off or change its range: report again when it does.
        subscription = options.OnChange(current =>
        {
            var now = (current.AgentStoreEnabled, current.AgentStoreMaxRange);
            if (now == advertised) return;
            advertised = now;
            CapabilityChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    public async ValueTask<IReadOnlyList<AgentCapability>> GetCapabilitiesAsync(CancellationToken cancellationToken) =>
        options.CurrentValue.AgentStoreEnabled ? [new AgentCapability(AgentCapabilities.PassingReplay, await DescribeAsync(cancellationToken))] : [];

    public async Task<PassingReplayCapability> DescribeAsync(CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var oldest = await context.Set<Model.Passing>().MinAsync(p => (DateTime?)p.Time, cancellationToken);
        return new PassingReplayCapability(PassingReplayModes.AgentStore,
            oldest is { } value ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : null,
            options.CurrentValue.AgentStoreMaxRange, SupportsLoopFilter: true);
    }

    public event EventHandler? CapabilityChanged;

    public void Dispose() => subscription?.Dispose();
}
