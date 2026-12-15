using VeloTime.Module.Export.Interface;

namespace VeloTime.Module.Export.Model;

/// <summary>One export of a riding session to a service, worked by <see cref="Service.ExportUploadWorker"/>.</summary>
public class ExportJob
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public Guid SessionId { get; init; }
    public string Provider { get; init; } = "";
    public ExportJobStatus Status { get; set; } = ExportJobStatus.Queued;
    /// <summary>The file to upload; cleared once the service has it.</summary>
    public byte[]? File { get; set; }
    public string Format { get; init; } = "fit";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    /// <summary>A hash of the samples the uploaded file was built from (<see cref="ExportContentHash"/>).</summary>
    public string ContentHash { get; init; } = "";
    /// <summary>The file has map positions: uploaded without the trainer flag, which would hide the map.</summary>
    public bool HasPositions { get; init; }
    /// <summary>Our id for the upload on the service, unique per job.</summary>
    public string ExternalId { get; init; } = "";
    public string? UploadId { get; set; }
    public string? RemoteActivityId { get; set; }
    /// <summary>Failed tries to reach the service; at <see cref="Service.ExportUploadWorker.MaximumAttempts"/> the job fails.</summary>
    public int Attempts { get; set; }
    /// <summary>Status checks while the service processes the upload; at <see cref="Service.ExportUploadWorker.MaximumPolls"/> the job fails.</summary>
    public int Polls { get; set; }
    public string? Error { get; set; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; set; }
    public DateTime NextAttemptAt { get; set; }
    /// <summary>Sent by auto-export rather than by the rider.</summary>
    public bool Automatic { get; init; }
    /// <summary>When a recompute changed the session after it was sent (its samples no longer match
    /// <see cref="ContentHash"/>); null while they match.</summary>
    public DateTime? OutOfDateAt { get; set; }
    /// <summary>A done activity's <see cref="Name"/> and <see cref="Description"/> changed and wait to be written to the
    /// service from this time (the only change Strava allows).</summary>
    public DateTime? UpdateDueAt { get; set; }
}
