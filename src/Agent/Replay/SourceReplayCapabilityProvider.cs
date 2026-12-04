using Microsoft.Extensions.DependencyInjection;
using VeloTime.Agent.Capabilities;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Interface.Messages.Events;

namespace VeloTime.Agent.Replay;

/// <summary>
/// Advertises <c>Source</c> passing replays when the agent registered an <see cref="IPassingReplaySource"/> and it can
/// replay right now. The source is resolved on first use, because <c>ConfigureAgent</c> runs before the agent registers
/// its own services.
/// </summary>
public sealed class SourceReplayCapabilityProvider(IServiceProvider services) : IAgentCapabilityProvider
{
    private readonly Lazy<IPassingReplaySource?> source = new(services.GetService<IPassingReplaySource>);

    /// <summary>The agent's source, or null when it has none.</summary>
    public IPassingReplaySource? Source => source.Value;

    /// <summary>The source's current limits with the mode forced to <c>Source</c>, or null when it cannot replay now.</summary>
    public PassingReplayCapability? Describe() =>
        Source?.Describe() is { } capability ? capability with { Mode = PassingReplayModes.Source } : null;

    public ValueTask<IReadOnlyList<AgentCapability>> GetCapabilitiesAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<AgentCapability>>(
            Describe() is { } capability ? [new AgentCapability(AgentCapabilities.PassingReplay, capability)] : []);

    public event EventHandler? CapabilityChanged
    {
        add { if (Source is { } s) s.CapabilityChanged += value; }
        remove { if (Source is { } s) s.CapabilityChanged -= value; }
    }
}
