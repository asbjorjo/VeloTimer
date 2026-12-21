namespace VeloTime.WebUI.Mud.Client.ViewModel;

/// <summary>
/// The rider's AI assistant connection (docs/mcp-server-plan.md, phase 4 "Connected assistants"): every assistant that
/// signs in through the VeloTime MCP server uses the one OAuth client <see cref="ClientId"/>, so its Keycloak consent
/// and sessions cover them all. <see cref="ServerUrl"/> is the MCP server's address to add in an assistant, when set.
/// </summary>
public class AssistantConnectionView
{
    /// <summary>The OAuth client id riders enter in their assistant.</summary>
    public const string McpClientId = "velotime-mcp";

    public string ClientId { get; set; } = McpClientId;
    public string? ServerUrl { get; set; }
    /// <summary>The rider approved an assistant and that approval still stands.</summary>
    public bool Connected { get; set; }
    /// <summary>When the rider first approved an assistant (UTC).</summary>
    public DateTimeOffset? ConnectedSince { get; set; }
    /// <summary>When the approval last changed, for example a new assistant approved (UTC).</summary>
    public DateTimeOffset? UpdatedAt { get; set; }
    /// <summary>An assistant holds a long-lived sign-in (offline access) that keeps working until disconnected.</summary>
    public bool OfflineAccess { get; set; }
    /// <summary>An assistant has a live sign-in session now.</summary>
    public bool InUse { get; set; }
}
