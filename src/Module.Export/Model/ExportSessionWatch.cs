namespace VeloTime.Module.Export.Model;

/// <summary>
/// A rider's session to look at once it has closed (docs/session-export-plan.md, phase 3): to send it automatically, or,
/// when it was sent before and changed since, to flag the export out of date and update its title and description.
/// Written from <c>RidingSessionChangedV1</c> events, worked by <see cref="Service.AutoExportWorker"/>.
/// </summary>
public class ExportSessionWatch
{
    public Guid SessionId { get; init; }
    public Guid UserId { get; set; }
    /// <summary>When Statistics announced <see cref="UserId"/> as the owner (the event's time). An older event never
    /// replaces a newer owner, since events can arrive out of order.</summary>
    public DateTime OwnerAt { get; set; }
    /// <summary>When to look: the session's close time plus a settle delay. Only moves later.</summary>
    public DateTime DueAt { get; set; }
    /// <summary>Failed tries to read the session; the watch is dropped after <see cref="Service.AutoExportWorker.MaximumAttempts"/>.</summary>
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; set; }
}
