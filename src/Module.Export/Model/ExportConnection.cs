using VeloTime.Module.Export.Interface;

namespace VeloTime.Module.Export.Model;

/// <summary>
/// A rider's grant to send activities to one service (docs/session-export-plan.md "Strava specifics"). Tokens are
/// stored protected with ASP.NET Data Protection and never leave the Export service.
/// </summary>
public class ExportConnection
{
    public Guid UserId { get; init; }
    public string Provider { get; init; } = "";
    /// <summary>The rider's account on the service (Strava athlete id).</summary>
    public string RemoteAccountId { get; set; } = "";
    /// <summary>The scopes the rider granted, comma separated as the service reports them.</summary>
    public string Scopes { get; set; } = "";
    public string AccessTokenProtected { get; set; } = "";
    public string RefreshTokenProtected { get; set; } = "";
    public DateTime AccessTokenExpiresAt { get; set; }
    public ExportConnectionStatus Status { get; set; } = ExportConnectionStatus.Connected;
    public DateTime ConnectedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    /// <summary>When an (unsigned) revoke event was last checked with Strava; such checks are throttled.</summary>
    public DateTime? RevokeCheckedAt { get; set; }
}
