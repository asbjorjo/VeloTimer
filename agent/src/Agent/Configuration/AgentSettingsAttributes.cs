namespace VeloTime.Agent.Configuration;

/// <summary>
/// A setting Admin edits write-only: stored encrypted, never shown again (<c>x-velotime-secret</c>). Only string settings
/// can be secret.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class AgentSecretAttribute : Attribute;

/// <summary>
/// A setting the agent applies by restarting (<c>x-velotime-restart</c>): a new value is stored, the agent reports
/// <c>RestartPending</c>, stops with exit code 75 and its service manager starts it again. Use it for settings read once
/// at start-up, or through <c>IOptions&lt;T&gt;</c> rather than <c>IOptionsMonitor&lt;T&gt;</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class RestartRequiredAttribute : Attribute;
