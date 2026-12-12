namespace VeloTime.Agent.Enrollment;

/// <summary>
/// What the agent received when it enrolled (docs/agent-onboarding-plan.md, section 5): its ID, its long-lived secret and
/// the Service Bus entities its tokens cover. One row in <c>agent.identity</c>, next to the outbox.
/// </summary>
public class AgentIdentity
{
    /// <summary>Always <see cref="SingletonId"/>: an agent database holds one identity.</summary>
    public int Id { get; set; } = SingletonId;
    public const int SingletonId = 1;

    public required string AgentId { get; set; }
    /// <summary>The secret the agent sends as a bearer token to the token endpoint. Only the agent and its database hold it.</summary>
    public required string AgentSecret { get; set; }
    /// <summary>
    /// SHA-256 of the normalised enrollment code that produced this identity. A different code in configuration means the
    /// administrator issued a new one (a re-install, or a revoked agent), so the agent enrolls again.
    /// </summary>
    public required string EnrollmentCodeHash { get; set; }
    /// <summary>The Service Bus namespace host; null when the token service was not configured at enrollment.</summary>
    public string? FullyQualifiedNamespace { get; set; }
    public required string AgentTopic { get; set; }
    public required string ControlTopic { get; set; }
    public required string ControlSubscription { get; set; }
    public DateTime EnrolledAtUtc { get; set; }
    /// <summary>
    /// The API root the agent enrolled with, from its enrollment code (or <c>Agent:ApiUrl</c>), so later starts need
    /// neither (docs/agent-remote-configuration-plan.md, section 1). Null for agents enrolled before it was stored.
    /// </summary>
    public string? ApiUrl { get; set; }
}
