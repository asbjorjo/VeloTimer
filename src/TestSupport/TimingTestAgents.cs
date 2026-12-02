using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Service;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.TestSupport;

/// <summary>
/// Timing refuses messages from agents nobody registered (docs/agent-onboarding-plan.md). Tests that feed agent
/// observations register their agents first, as an administrator would.
/// </summary>
public static class TimingTestAgents
{
    /// <summary>Adds an Active installation for each agent ID that has none.</summary>
    public static async Task RegisterAsync(TimingDbContext storage, params string[] agentIds)
    {
        foreach (var agentId in agentIds.Distinct())
        {
            if (await storage.Set<Installation>().AnyAsync(i => i.AgentId == agentId)) continue;
            var installation = new Installation { Id = Guid.NewGuid(), AgentId = agentId, AgentStatus = AgentStatus.Active };
            storage.Add(installation);
            await storage.SaveChangesAsync();
            storage.Entry(installation).State = EntityState.Detached;
        }
    }

    /// <summary>An <see cref="IAgentService"/> that registers each observation's agent before recording it.</summary>
    public sealed class RegisteringAgentService(IAgentService inner, TimingDbContext storage) : IAgentService
    {
        public async Task<PassingRegistration> RegisterPassingAsync(PassingObservation observation, CancellationToken cancellationToken = default)
        {
            await RegisterAsync(storage, observation.AgentId);
            return await inner.RegisterPassingAsync(observation, cancellationToken);
        }
    }
}
