namespace VeloTime.Module.Export.Model;

/// <summary>
/// A service's app-wide rate-limit pause, shared by every Export replica: no replica calls the service before
/// <see cref="PausedUntil"/>. Only ever moves forward.
/// </summary>
public sealed class ExportRateLimit
{
    public required string Provider { get; set; }
    public DateTime PausedUntil { get; set; }
}
