namespace VeloTime.Module.Timing.Model;

public enum AgentCredentialKind
{
    /// <summary>A one-time code an administrator hands the operator; traded for an <see cref="Agent"/> credential.</summary>
    Enrollment = 0,
    /// <summary>The agent's own long-lived secret, used to fetch Service Bus tokens.</summary>
    Agent = 1
}

/// <summary>
/// A secret that identifies an installation's agent (docs/agent-onboarding-plan.md). Only a SHA-256 hash of the
/// secret is stored; the secret itself is shown once. At most one live credential of each kind per installation.
/// </summary>
public class AgentCredential
{
    public Guid Id { get; init; }
    public Guid InstallationId { get; init; }
    public AgentCredentialKind Kind { get; init; }
    /// <summary>Lowercase hex SHA-256 of the normalised secret.</summary>
    public required string SecretHash { get; init; }
    public DateTime CreatedAt { get; init; }
    /// <summary>When an enrollment code stops working; null for agent credentials.</summary>
    public DateTime? ExpiresAt { get; init; }
    /// <summary>When an enrollment code was traded in; when an agent credential last fetched a token.</summary>
    public DateTime? UsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}
