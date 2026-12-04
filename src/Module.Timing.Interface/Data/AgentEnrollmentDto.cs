namespace VeloTime.Module.Timing.Interface.Data;

/// <summary>An agent's first call (docs/agent-onboarding-plan.md, section 3): the one-time code from the administrator.</summary>
public class AgentEnrollRequest
{
    /// <summary>The enrollment code, e.g. <c>VT-ABCDE-FGHIJ-KLMNO-PQRS2</c>. Case, spaces and dashes don't matter.</summary>
    public required string EnrollmentCode { get; init; }
}

/// <summary>The result of enrollment. The agent secret is returned once; the agent stores it and uses it to fetch tokens.</summary>
public class AgentEnrollmentDTO
{
    public required string AgentId { get; init; }
    /// <summary>The agent's long-lived secret, sent as a bearer token to the token endpoint.</summary>
    public required string AgentSecret { get; init; }
    /// <summary>The Service Bus namespace host, e.g. <c>velotime.servicebus.windows.net</c>; null until token signing is configured.</summary>
    public string? FullyQualifiedNamespace { get; init; }
    /// <summary>The topic the agent publishes to.</summary>
    public required string AgentTopic { get; init; }
    /// <summary>The topic carrying commands to agents.</summary>
    public required string ControlTopic { get; init; }
    /// <summary>The agent's subscription on <see cref="ControlTopic"/>: its agent ID.</summary>
    public required string ControlSubscription { get; init; }
}

/// <summary>A Service Bus shared access signature for one entity.</summary>
public class AgentSasTokenDTO
{
    /// <summary>The full token, <c>SharedAccessSignature sr=…&amp;sig=…&amp;se=…&amp;skn=…</c>.</summary>
    public required string Token { get; init; }
    public DateTime ExpiresAtUtc { get; init; }
}

/// <summary>The tokens an enrolled agent needs. Refresh at half-life; each lasts one hour.</summary>
public class AgentTokensDTO
{
    public required string AgentId { get; init; }
    public required string FullyQualifiedNamespace { get; init; }
    public required string AgentTopic { get; init; }
    public required string ControlTopic { get; init; }
    public required string ControlSubscription { get; init; }
    /// <summary>Send rights on <see cref="AgentTopic"/>.</summary>
    public required AgentSasTokenDTO Send { get; init; }
    /// <summary>Listen rights on the agent's own subscription of <see cref="ControlTopic"/>.</summary>
    public required AgentSasTokenDTO Listen { get; init; }
}
