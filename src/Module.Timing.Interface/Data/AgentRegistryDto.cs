namespace VeloTime.Module.Timing.Interface.Data;

/// <summary>
/// The installation's pull-only login to the agent container registry (docs/agent-registry-access-plan.md). Passwords
/// are never included: they are shown once, when generated.
/// </summary>
public class AgentRegistryAccessDTO
{
    /// <summary>False when the Timing API has no agent registry configured; nothing else is set then.</summary>
    public bool Configured { get; init; }
    /// <summary>The registry host the operator logs in to, e.g. <c>velotimeagents.azurecr.io</c>.</summary>
    public string? LoginServer { get; init; }
    /// <summary>The installation's registry user name; the same for every password.</summary>
    public string? Username { get; init; }
    /// <summary>True once a login has been issued and not revoked.</summary>
    public bool Issued { get; init; }
    /// <summary>The login's passwords (at most two), without their values.</summary>
    public List<AgentRegistryPasswordInfoDTO> Passwords { get; init; } = [];
    /// <summary>Images the login may pull, as <c>&lt;login server&gt;/&lt;repository&gt;</c>, when configured.</summary>
    public List<string> Images { get; init; } = [];
}

/// <summary>One password slot of a registry login.</summary>
public class AgentRegistryPasswordInfoDTO
{
    /// <summary><c>password1</c> or <c>password2</c>.</summary>
    public required string Name { get; init; }
    public DateTime? CreatedAtUtc { get; init; }
    /// <summary>When the password stops working.</summary>
    public DateTime? ExpiresAtUtc { get; init; }
}

/// <summary>A newly generated registry password. Shown once; the registry keeps no readable copy.</summary>
public class AgentRegistryPasswordDTO
{
    public required string LoginServer { get; init; }
    public required string Username { get; init; }
    public required string Password { get; init; }
    public DateTime ExpiresAtUtc { get; init; }
    /// <summary>The slot that received it; the other slot, if set, keeps working until it expires.</summary>
    public required string PasswordName { get; init; }
}
