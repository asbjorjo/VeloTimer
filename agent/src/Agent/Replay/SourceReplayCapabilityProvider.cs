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

    /// <summary>
    /// The source's current limits with the mode forced to <c>Source</c>, or null when it cannot replay now. That includes
    /// a source with <see cref="PassingReplayCapability.Loops"/> of which none is available, or of which some are not
    /// while requests cannot be limited to the others.
    /// </summary>
    public PassingReplayCapability? Describe()
    {
        if (Source?.Describe() is not { } capability) return null;
        capability = capability with { Mode = PassingReplayModes.Source };
        if (capability.Loops is not { Count: > 0 } reported) return capability with { Loops = null };
        if (!reported.Any(loop => loop.Available)) return null;
        if (!capability.SupportsLoopFilter && reported.Any(loop => !loop.Available)) return null;
        // The mode reaches as far back as the loop that reaches furthest, so a range only that loop covers is accepted.
        var loops = reported.Select(loop => loop with { OldestAvailableUtc = loop.OldestAvailableUtc ?? capability.OldestAvailableUtc }).ToList();
        var available = loops.Where(loop => loop.Available).ToList();
        return capability with
        {
            Loops = loops,
            OldestAvailableUtc = available.Any(loop => loop.OldestAvailableUtc is null) ? null : available.Min(loop => loop.OldestAvailableUtc)
        };
    }

    public ValueTask<IReadOnlyList<AgentCapability>> GetCapabilitiesAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<AgentCapability>>(
            Describe() is { } capability ? [new AgentCapability(AgentCapabilities.PassingReplay, capability)] : []);

    public event EventHandler? CapabilityChanged
    {
        add { if (Source is { } s) s.CapabilityChanged += value; }
        remove { if (Source is { } s) s.CapabilityChanged -= value; }
    }
}
