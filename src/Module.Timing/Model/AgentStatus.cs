namespace VeloTime.Module.Timing.Model;

/// <summary>
/// Where an installation's agent is in onboarding (docs/agent-onboarding-plan.md). Stored as text.
/// </summary>
public enum AgentStatus
{
    /// <summary>Registered by an administrator; the agent has not enrolled yet.</summary>
    Pending = 0,
    /// <summary>Enrolled: the agent holds its own credential.</summary>
    Active = 1,
    /// <summary>Switched off by an administrator: its messages are dead-lettered and its credentials no longer work.</summary>
    Revoked = 2
}
