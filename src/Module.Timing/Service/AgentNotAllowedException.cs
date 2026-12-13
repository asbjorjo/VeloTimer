namespace VeloTime.Module.Timing.Service;

/// <summary>Why a message from an agent is refused.</summary>
public enum AgentRejection
{
    /// <summary>No installation is registered for the agent ID.</summary>
    UnknownAgent,
    /// <summary>The installation's agent has been revoked.</summary>
    RevokedAgent,
    /// <summary>The installation is registered but its agent has not enrolled yet.</summary>
    PendingAgent
}

/// <summary>
/// A message came from an agent that is not registered, not enrolled yet, or revoked (docs/agent-onboarding-plan.md). The
/// Timing processor dead-letters such messages with <see cref="Reason"/> as the dead-letter reason.
/// </summary>
public sealed class AgentNotAllowedException(string agentId, AgentRejection reason)
    : Exception(reason switch
    {
        AgentRejection.UnknownAgent => $"No installation is registered for agent '{agentId}'. Register it in Admin → Timing installations.",
        AgentRejection.PendingAgent => $"The agent '{agentId}' has not enrolled yet. Give the operator an enrollment code from Admin → Timing installations.",
        _ => $"The agent '{agentId}' has been revoked."
    })
{
    public string AgentId { get; } = agentId;
    public AgentRejection Reason { get; } = reason;
}
