namespace VeloTime.Module.Timing.Interface.Data;

/// <param name="FacilityValidFromUtc">When a facility change takes effect. Omitted: now, or the installation's
/// whole history when it has never been assigned. Backdating recomputes statistics from that instant.</param>
/// <param name="AgentType">The agent type expected to run here (for example <c>Legacy</c>), so its settings can be
/// edited before the agent first reports (docs/agent-remote-configuration-plan.md, section 7). Null keeps the current
/// value and empty clears it. Ignored once the agent has reported its capabilities: its own report wins.</param>
public sealed record SaveInstallationRequest(Guid? FacilityId, string AgentId, string TimingSystem, string Description,
    DateTime? FacilityValidFromUtc = null, string? AgentType = null);
public sealed record SaveTimingPointRequest(string SystemId, string Description);
public sealed record SaveTransponderRequest(string Label);