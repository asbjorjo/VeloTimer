namespace VeloTime.Module.Notifications.Interface.Data;

/// <summary>What the reporter wrote, and what WebUI filled in about where it happened.</summary>
/// <param name="Id">Made by the sender, so that sending the same report again does not store it twice.</param>
public sealed record CreateBugReportRequest(Guid Id, string Feature, string Page, string Version, string Language, string WhatHappened,
    string? Steps = null, string? Browser = null);

/// <param name="ReporterName">The name from the reporter's account when they sent it.</param>
/// <param name="HandledAtUtc">Null until an administrator marks the report as handled.</param>
public sealed record BugReportDTO(Guid Id, DateTimeOffset CreatedAtUtc, string? ReporterName, string Feature, string Page, string Version,
    string Language, string? Browser, string WhatHappened, string? Steps, DateTimeOffset? HandledAtUtc);

public sealed record SetBugReportHandledRequest(bool Handled);
