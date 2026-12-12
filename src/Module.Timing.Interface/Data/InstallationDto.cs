namespace VeloTime.Module.Timing.Interface.Data;

public class InstallationDTO
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid FacilityId { get; set; } = Guid.Empty;
    public string AgentId { get; set; } = string.Empty;
    /// <summary>Onboarding state of the agent: <c>Pending</c>, <c>Active</c> or <c>Revoked</c>.</summary>
    public string AgentStatus { get; set; } = "Pending";
    /// <summary>When the installation's unused enrollment code expires; null when it has none.</summary>
    public DateTime? EnrollmentCodeExpiresAtUtc { get; set; }
    /// <summary>When the agent last fetched Service Bus tokens with its agent secret; null when it never has.</summary>
    public DateTime? AgentTokenFetchedAtUtc { get; set; }
    public DateTime? LastSeen { get; set; }
    public List<TimingPointDTO> TimingPoints { get; init; } = new();
    public required TimingSystemDTO TimingSystem { get; set; }
    public string Description { get; set; } = string.Empty;
    /// <summary>
    /// The agent type: from the agent's latest capability report, or the one an administrator expects before it
    /// reports. Null when neither is known.
    /// </summary>
    public string? AgentType { get; set; }
    /// <summary>The agent's latest capability report; null when the agent has never sent one.</summary>
    public AgentCapabilitiesDTO? Capabilities { get; set; }
}

/// <summary>A one-time enrollment code for an agent (docs/agent-onboarding-plan.md). Shown once; only its hash is kept.</summary>
public class EnrollmentCodeDTO
{
    public required string AgentId { get; init; }
    /// <summary>
    /// The code to give the operator: <c>VT1.&lt;API address&gt;.&lt;secret&gt;</c> (docs/agent-remote-configuration-plan.md,
    /// section 1), or a bare <c>VT-ABCDE-FGHIJ-KLMNO-PQRS2</c> when the API has no enrollment address configured.
    /// </summary>
    public required string Code { get; init; }
    public DateTime ExpiresAtUtc { get; init; }
    /// <summary>The API address the code carries; null for a bare code.</summary>
    public string? ApiUrl { get; init; }
}
