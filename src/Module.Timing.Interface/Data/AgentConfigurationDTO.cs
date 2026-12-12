using System.Text.Json;

namespace VeloTime.Module.Timing.Interface.Data;

/// <summary>
/// An installation's agent configuration as Admin sees it (docs/agent-remote-configuration-plan.md, section 7). Secret
/// values are never included; <see cref="AgentConfigurationVersionDTO.SecretKeys"/> says which are set.
/// </summary>
public class AgentConfigurationDTO
{
    public Guid InstallationId { get; init; }
    /// <summary>The settings to edit; null while no agent of this type has reported any.</summary>
    public AgentConfigurationSchemaDTO? Schema { get; init; }
    /// <summary>The latest saved version; null before the first save.</summary>
    public AgentConfigurationVersionDTO? Current { get; init; }
    /// <summary>The agent's latest report about its configuration; null before it sent one.</summary>
    public AgentConfigurationStatusDTO? Status { get; init; }
    /// <summary>
    /// Why the current version does not fit the schema (for example after an agent upgrade changed its settings), as
    /// <c>section.key: message</c>. Empty when it fits.
    /// </summary>
    public List<string> Problems { get; init; } = [];
    /// <summary>Whether the Timing API can store secret settings (<c>Agents:ConfigurationKey</c> is set).</summary>
    public bool SecretStorageConfigured { get; init; }
    /// <summary>Whether the agent is told about a save at once; otherwise it picks the change up when it next polls.</summary>
    public bool AgentNotifiedOnSave { get; init; }
}

public class AgentConfigurationSchemaDTO
{
    public Guid Id { get; init; }
    public required string AgentType { get; init; }
    public required string AgentVersion { get; init; }
    public DateTime ReportedAtUtc { get; init; }
    /// <summary>True when this installation's own agent reported it; false when borrowed from another agent of the type.</summary>
    public bool ReportedByThisAgent { get; init; }
    /// <summary>Section name to JSON Schema.</summary>
    public required Dictionary<string, JsonElement> Sections { get; init; }
}

public class AgentConfigurationVersionDTO
{
    public int Version { get; init; }
    /// <summary>Section name to an object of non-secret values.</summary>
    public required Dictionary<string, JsonElement> Values { get; init; }
    /// <summary>Secret settings that are set, as <c>section.key</c>.</summary>
    public List<string> SecretKeys { get; init; } = [];
    /// <summary>Secret settings this version set or replaced, as <c>section.key</c>.</summary>
    public List<string> ChangedSecretKeys { get; init; } = [];
    public DateTime CreatedAtUtc { get; init; }
    public Guid? CreatedByUserId { get; init; }
    public string? Comment { get; init; }
}

public class AgentConfigurationStatusDTO
{
    public int Version { get; init; }
    public required string State { get; init; }
    public List<string> Errors { get; init; } = [];
    public List<string> LocalOverrides { get; init; } = [];
    public DateTime ReportedAtUtc { get; init; }
}

/// <summary>Saves a new configuration version.</summary>
public class SaveAgentConfigurationRequest
{
    /// <summary>The version the edit started from (0 before the first save); a different current version is a conflict.</summary>
    public int ExpectedVersion { get; init; }
    /// <summary>Section name to an object of non-secret values. Settings left out take the agent's defaults.</summary>
    public required Dictionary<string, JsonElement> Values { get; init; }
    /// <summary>Secrets to set or replace, as <c>section.key</c> to the new value. Secrets left out stay as they are.</summary>
    public Dictionary<string, string>? Secrets { get; init; }
    /// <summary>Secrets to clear, as <c>section.key</c>.</summary>
    public List<string>? ClearSecrets { get; init; }
    public string? Comment { get; init; }
}
