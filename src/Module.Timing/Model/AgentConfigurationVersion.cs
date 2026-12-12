namespace VeloTime.Module.Timing.Model;

/// <summary>
/// One saved version of an installation's agent configuration. Versions are never changed; a save adds the next one.
/// Secret values are not here: <see cref="SecretKeys"/> names the secrets that are set, and their values live in
/// <see cref="AgentConfigurationSecret"/>.
/// </summary>
public class AgentConfigurationVersion
{
    public Guid Id { get; init; }
    public Guid InstallationId { get; init; }
    /// <summary>1 for the first save of an installation, then one more for each save.</summary>
    public int Version { get; init; }
    /// <summary>The non-secret values as one JSON object, section name to an object of values.</summary>
    public required string ValuesJson { get; init; }
    /// <summary>The secrets set in this version, as <c>section.key</c> paths.</summary>
    public List<string> SecretKeys { get; init; } = [];
    /// <summary>The secrets this save set or replaced, as <c>section.key</c> paths.</summary>
    public List<string> ChangedSecretKeys { get; init; } = [];
    /// <summary>The schema the values were checked against.</summary>
    public Guid? SchemaId { get; init; }
    public Guid? CreatedByUserId { get; init; }
    public DateTime CreatedAt { get; init; }
    public string? Comment { get; init; }
}
