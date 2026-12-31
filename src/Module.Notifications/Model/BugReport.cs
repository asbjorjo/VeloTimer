namespace VeloTime.Module.Notifications.Model;

/// <summary>A signed-in user's bug report. Its id is also the id of the notice that tells platform admins about it.</summary>
public sealed class BugReport
{
    public Guid Id { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public required string ReporterIssuer { get; set; }
    public required string ReporterSubject { get; set; }
    public string? ReporterName { get; set; }
    public required string Feature { get; set; }
    public required string Page { get; set; }
    public required string Version { get; set; }
    public required string Language { get; set; }
    public string? Browser { get; set; }
    public required string WhatHappened { get; set; }
    public string? Steps { get; set; }
    public DateTimeOffset? HandledAtUtc { get; set; }
}
