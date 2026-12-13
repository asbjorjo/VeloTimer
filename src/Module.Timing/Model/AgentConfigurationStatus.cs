namespace VeloTime.Module.Timing.Model;

/// <summary>The agent's latest report on its configuration (<c>AgentConfigurationStatusV1</c>), one row per installation.</summary>
public class AgentConfigurationStatus
{
    public Guid InstallationId { get; init; }
    /// <summary>The version the report is about; 0 when the agent has none.</summary>
    public int Version { get; set; }
    /// <summary>One of <c>AgentConfiguration.States</c>.</summary>
    public required string State { get; set; }
    public List<string> Errors { get; set; } = [];
    public List<string> LocalOverrides { get; set; } = [];
    public DateTime ReportedAt { get; set; }
}
