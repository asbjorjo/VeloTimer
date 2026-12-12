namespace VeloTime.Module.Timing.Model;

/// <summary>
/// A set of section schemas an agent reported (docs/agent-remote-configuration-plan.md, section 2). Stored once per
/// agent type and content: agents of the same type and version share one row.
/// </summary>
public class AgentConfigurationSchema
{
    public Guid Id { get; init; }
    /// <summary>The agent type from the report, e.g. <c>X2</c>.</summary>
    public required string AgentType { get; init; }
    /// <summary>Lowercase hex SHA-256 of <see cref="SectionsJson"/>.</summary>
    public required string ContentHash { get; init; }
    /// <summary>The agent version that first reported this content.</summary>
    public required string AgentVersion { get; init; }
    /// <summary>The section schemas as one JSON object, section name to schema.</summary>
    public required string SectionsJson { get; init; }
    /// <summary>When an agent last reported this content.</summary>
    public DateTime ReportedAt { get; set; }
}
