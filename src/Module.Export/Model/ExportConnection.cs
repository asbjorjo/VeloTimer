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
    /// <summary>Send each new session once it closes (docs/session-export-plan.md, phase 3). Off by default.</summary>
    public bool AutoExport { get; set; }
    /// <summary>When auto-export was last turned on: sessions that started before it are not sent.</summary>
    public DateTime? AutoExportFrom { get; set; }
    /// <summary>How Export writes titles and descriptions itself: the rider's UI language, number locale and units, last
    /// given when turning auto-export on or sending a session. Null until then.</summary>
    /// <summary>A notice to the rider that the service needs reconnecting, not yet delivered (auto-export riders only;
    /// docs/session-export-plan.md, phase 3). The id makes delivery idempotent.</summary>
    public Guid? ReconnectNoticeId { get; set; }
    public DateTime? ReconnectNoticeDueAt { get; set; }
    public int ReconnectNoticeAttempts { get; set; }
    public string? TextLanguage { get; set; }
    public string? TextNumberLocale { get; set; }
    public string? TextDistanceUnit { get; set; }
    public string? TextSpeedUnit { get; set; }

    public Interface.ExportTextSettings? Text =>
        TextLanguage is null || TextNumberLocale is null || TextDistanceUnit is null || TextSpeedUnit is null
            ? null : new(TextLanguage, TextNumberLocale, TextDistanceUnit, TextSpeedUnit);

    public void SetText(Interface.ExportTextSettings text) =>
        (TextLanguage, TextNumberLocale, TextDistanceUnit, TextSpeedUnit) = (text.Language, text.NumberLocale, text.DistanceUnit, text.SpeedUnit);
}
