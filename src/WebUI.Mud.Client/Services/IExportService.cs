using VeloTime.Module.Export.Interface;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// Sending riding sessions to services such as Strava (docs/session-export-plan.md). Only the signed-in rider's own
/// sessions and connections; coaches download files instead.
/// </summary>
public interface IExportService
{
    Task<IReadOnlyList<ExportConnectionDTO>> GetConnectionsAsync(CancellationToken cancellationToken = default);

    /// <summary>The service's consent page; <paramref name="returnPath"/> is where the browser lands afterwards.</summary>
    Task<string> StartConnectAsync(string provider, string returnPath, CancellationToken cancellationToken = default);

    Task DisconnectAsync(string provider, CancellationToken cancellationToken = default);

    /// <summary>Turns sending each new session once it closes on or off; <see cref="UpdateAutoExportRequest.Text"/> carries
    /// the rider's language and units for the titles Export writes.</summary>
    Task<ExportConnectionDTO> SetAutoExportAsync(string provider, UpdateAutoExportRequest request, CancellationToken cancellationToken = default);

    /// <summary>Queues the session's FIT file for the service, with the title and description the page composed.</summary>
    Task<ExportJobDTO> SendSessionAsync(Guid sessionId, SendSessionRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ExportJobDTO>> GetSessionExportsAsync(Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>The facilities the rider saved lap points for; laps start at the lap line everywhere else.</summary>
    Task<IReadOnlyList<ExportLapPointsDTO>> GetLapPointsAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves the course points laps start at for a facility, for the session page and automatic sends; none for the
    /// lap line.</summary>
    Task<ExportLapPointsDTO> SaveLapPointsAsync(Guid facilityId, IReadOnlyList<Guid> coursePointIds, CancellationToken cancellationToken = default);
}

/// <summary>What the session page sends: the service and the activity's title and description in the rider's
/// language and units. The BFF builds the file from the session itself. <see cref="Again"/> sends a session that was
/// already sent, after the rider deleted the activity on the service. <see cref="Text"/> is the same language and units,
/// kept so Export can rewrite the title and description after a recompute. <see cref="LapPoints"/> are the course points that
/// start a new lap; null or empty for the layout's lap line.</summary>
public sealed record SendSessionRequest(string Provider, string Name, string? Description, bool Again = false, ExportTextSettings? Text = null,
    IReadOnlyList<Guid>? LapPoints = null);

/// <summary>The rider's language and units as Export needs them to write activity titles (docs/session-export-plan.md, phase 3).</summary>
public static class ExportText
{
    public static ExportTextSettings From(EffectiveDisplaySettings display) => new(
        System.Globalization.CultureInfo.CurrentUICulture.Name == "nb-NO" ? "nb-NO" : "en",
        string.IsNullOrEmpty(display.NumberCulture.Name) ? "en" : display.NumberCulture.Name,
        display.DistanceUnit,
        display.SpeedUnit);
}

/// <summary>An export call failed; <see cref="Code"/> is the Export API's problem code (for example
/// <c>not_connected</c>, <c>already_exported</c>, <c>scope_missing</c>) when it gave one.</summary>
public sealed class ExportFailure(System.Net.HttpStatusCode status, string? code, string message, string? returnPath = null)
    : HttpRequestException(message, null, status)
{
    public string? Code { get; } = code;
    /// <summary>For a connect that failed after its state was verified: the page the rider started from.</summary>
    public string? ReturnPath { get; } = returnPath;
}

/// <summary>Routes shared by the BFF and the browser client.</summary>
public static class ExportRoutes
{
    public const string Connections = "api/me/export/connections";
    /// <summary>Where the provider's consent page sends the browser back (registered as the Strava app's callback domain).</summary>
    public const string StravaCallback = "/export/strava/callback";
    /// <summary>The account tab the connections live on, beside the linked sign-in accounts.</summary>
    public static readonly string AccountPage = "/" + RiderRoutes.AccountTab("security").TrimStart('/');
    /// <summary>Query values the callback adds to the return path.</summary>
    public const string ResultQuery = "export";

    public static string Authorize(string provider) => $"{Connections}/{Uri.EscapeDataString(provider)}/authorize";
    public static string Connection(string provider) => $"{Connections}/{Uri.EscapeDataString(provider)}";
    public static string AutoExport(string provider) => $"{Connections}/{Uri.EscapeDataString(provider)}/auto-export";
    public const string LapPoints = "api/me/export/lap-points";
    public static string FacilityLapPoints(Guid facilityId) => $"{LapPoints}/{facilityId:D}";
    public static string SessionExports(Guid sessionId) => $"api/me/sessions/{sessionId:D}/exports";
}
