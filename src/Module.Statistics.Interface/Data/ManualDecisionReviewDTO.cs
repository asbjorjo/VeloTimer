using System.Text.Json.Serialization;

namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>Why a recompute could not keep a manual invalidation.</summary>
public enum ManualDecisionReviewOutcome
{
    /// <summary>The recompute no longer derives the entry.</summary>
    Removed = 0,
    /// <summary>The entry still exists, but its measured values changed, so the decision was lifted.</summary>
    Changed = 1
}

/// <summary>What a moderator did with a <see cref="ManualDecisionReviewDTO"/>.</summary>
public enum ManualDecisionReviewResolution
{
    /// <summary>The invalidation no longer applies; no entry was changed.</summary>
    Dismissed = 0,
    /// <summary>The invalidation was applied to the entry that replaced the reviewed one.</summary>
    Reapplied = 1
}

/// <summary>
/// An open review: a manual invalidation a recompute could not keep. The measurement and the decision (ChangedByUserId,
/// ChangedAtUtc, Note) are a snapshot from before the recompute. Times are UTC and the distance is in metres. The item
/// and configuration are null when they have been deleted since. CurrentEntry is the entry to compare with and re-apply
/// the invalidation to; null when no recorded entry of the same configuration and transponder overlaps the reviewed one.
/// </summary>
public sealed record ManualDecisionReviewDTO(
    Guid Id,
    ManualDecisionReviewOutcome Outcome,
    Guid EntryId,
    Guid? StatisticsItemId,
    string? StatisticsItemName,
    Guid? StatisticsItemConfigId,
    StatisticsConfigurationType? StatisticsItemConfigType,
    Guid FacilityId,
    Guid TransponderId,
    DateTimeOffset TimeStart,
    DateTimeOffset TimeEnd,
    TimeSpan Duration,
    double? DistanceMetres,
    Guid? ChangedByUserId,
    DateTimeOffset? ChangedAtUtc,
    string? Note,
    DateTimeOffset CreatedAtUtc,
    ManualDecisionReviewEntryDTO? CurrentEntry);

/// <summary>
/// The recorded entry that replaced a reviewed one: the same entry when it still exists, otherwise the one that overlaps
/// it the longest.
/// </summary>
public sealed record ManualDecisionReviewEntryDTO(
    Guid Id,
    Guid FacilityId,
    DateTimeOffset TimeStart,
    DateTimeOffset TimeEnd,
    TimeSpan Duration,
    double? DistanceMetres,
    bool IsValid,
    StatisticsEntryInvalidReason? InvalidReason);

/// <summary>A page of open reviews, newest first. Next is the opaque cursor of the following page; null on the last.</summary>
public sealed record ManualDecisionReviewsPageDTO(IReadOnlyList<ManualDecisionReviewDTO> Items, string? Next);

/// <summary>
/// Filters for open reviews. From (inclusive) and To (exclusive) limit the reviewed entry's completion time in UTC.
/// </summary>
public sealed record GetManualDecisionReviewsRequest(
    Guid? FacilityId = null,
    Guid? StatisticsItemId = null,
    Guid? StatisticsItemConfigId = null,
    Guid? TransponderId = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    string? Cursor = null,
    int PageSize = GetManualDecisionReviewsRequest.DefaultPageSize)
{
    public const int DefaultPageSize = 20;
    public const int MaximumPageSize = 100;
}

/// <summary>
/// Resolves a review. EntryId names the entry to invalidate: required for <see cref="ManualDecisionReviewResolution.Reapplied"/>
/// (the CurrentEntry the moderator saw) and not allowed for <see cref="ManualDecisionReviewResolution.Dismissed"/>.
/// Resolution must be present in the JSON: a missing one would otherwise read as 0, a dismissal.
/// </summary>
public sealed record ResolveManualDecisionReviewRequest([property: JsonRequired] ManualDecisionReviewResolution Resolution, Guid? EntryId = null);
