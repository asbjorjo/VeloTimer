namespace VeloTime.Module.Timing.Model;

/// <summary>
/// The current value of one secret setting, encrypted (<see cref="Service.AgentSecretProtector"/>). Only the agent
/// ever receives it in clear; Admin sees whether it is set.
/// </summary>
public class AgentConfigurationSecret
{
    public Guid InstallationId { get; init; }
    /// <summary>The setting as <c>section.key</c>.</summary>
    public required string Path { get; init; }
    /// <summary><c>v1:&lt;key id&gt;:&lt;base64 nonce, ciphertext and tag&gt;</c>.</summary>
    public required string Ciphertext { get; set; }
    public DateTime UpdatedAt { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}
