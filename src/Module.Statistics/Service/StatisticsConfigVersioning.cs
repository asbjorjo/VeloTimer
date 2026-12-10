using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Recompute;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Service;

/// <summary>
/// Keeps each configuration's dated <see cref="StatisticsConfigVersion"/> history (plan §4.1–4.2, C3).
/// Definitions are edited from an effective instant onward: the version spanning it is closed there, and that
/// version and every later one are replaced by copies carrying the changed values. Values the edit does not
/// change keep whatever each later version had, and history before the instant is never touched. Every edit
/// marks the results from its instant dirty, so a backdated edit recomputes exactly the affected history.
/// Callers add to the caller's context and save in the same transaction as the definition change.
/// </summary>
public static class StatisticsConfigVersioning
{
    /// <summary>The current values of <paramref name="config"/> and its item, as a transient version.</summary>
    public static StatisticsConfigVersion Snapshot(StatisticsItem item, StatisticsItemConfig config) => new()
    {
        StatisticsItemConfigId = config.Id,
        StatisticsItemId = item.Id,
        Distance = item.Distance,
        DistanceMode = item.DistanceMode,
        ItemMinDuration = item.MinDuration,
        ItemMaxDuration = item.MaxDuration,
        MinDuration = config.MinDuration,
        MaxDuration = config.MaxDuration,
        CoursePointStart = (config as SimpleStatisticsItemConfig)?.CoursePointStart ?? Guid.Empty,
        CoursePointEnd = (config as SimpleStatisticsItemConfig)?.CoursePointEnd ?? Guid.Empty,
        RequiredCourseLayoutId = (config as SimpleStatisticsItemConfig)?.RequiredCourseLayoutId,
        RequiredCoursePointIds = (config as SimpleStatisticsItemConfig)?.RequiredCoursePointIds.ToArray() ?? [],
        RequiredCoursePointsMatch = (config as SimpleStatisticsItemConfig)?.RequiredCoursePointsMatch ?? StatisticsRequiredPointsMatch.All,
        ParentConfigId = (config as MultiStatisticsItemConfig)?.ParentConfigId,
        Repetitions = (config as MultiStatisticsItemConfig)?.Repetitions,
        SetBestOnly = (config as MultiStatisticsItemConfig)?.SetBestOnly ?? false
    };

    /// <summary>
    /// Starts a new configuration's history at <paramref name="validFrom"/> (null: it counts all recorded
    /// history) with its current values, and marks that range dirty.
    /// </summary>
    public static StatisticsConfigVersion Create(StatisticsDbContext storage, StatisticsItem item, StatisticsItemConfig config,
        DateTime? validFrom, DateTime now)
    {
        var version = Initial(item, config, validFrom, now);
        storage.Add(version);
        StatisticsRecomputeScheduler.All(storage, RecomputeReason.Definition,
            new RecomputeCause(RecomputeJobTrigger.StatisticsConfiguration, config.Id), version.ValidFromUtc);
        return version;
    }

    /// <summary>A configuration's first version, open-ended from <paramref name="validFrom"/>; not yet added.</summary>
    public static StatisticsConfigVersion Initial(StatisticsItem item, StatisticsItemConfig config, DateTime? validFrom, DateTime now) =>
        Copy(Snapshot(item, config), Utc(validFrom), null, now);

    /// <summary>
    /// Applies the values that differ between <paramref name="before"/> and <paramref name="after"/> (snapshots
    /// of the same configuration) to its history from <paramref name="from"/> (null: all of it) onward, and marks
    /// that range dirty. Values in <paramref name="overwrite"/> are set to <paramref name="after"/>'s in every
    /// version from that instant, also where they equal <paramref name="before"/>: a dated edit replaces earlier
    /// values with the ones submitted. Versions whose values do not change are kept as they are. Returns false,
    /// changing nothing, when no version changes.
    /// </summary>
    public static async Task<bool> ApplyFromAsync(StatisticsDbContext storage, StatisticsConfigVersion before,
        StatisticsConfigVersion after, DateTime? from, DateTime now, CancellationToken cancellationToken,
        StatisticsValueScope overwrite = StatisticsValueScope.None)
    {
        if (before.StatisticsItemConfigId != after.StatisticsItemConfigId)
            throw new ArgumentException("Both snapshots must describe the same configuration.", nameof(after));
        if (overwrite == StatisticsValueScope.None && SameValues(before, after)) return false;
        from = Utc(from);
        var versions = await storage.Set<StatisticsConfigVersion>()
            .Where(v => v.StatisticsItemConfigId == after.StatisticsItemConfigId).ToListAsync(cancellationToken);
        var changed = false;
        foreach (var version in versions.Where(v => v.Overlaps(from, null)))
        {
            var patched = Patch(version, before, after, overwrite);
            if (SameValues(version, patched)) continue;
            changed = true;
            if (from is { } start && (version.ValidFromUtc is not { } begin || begin < start))
            {
                // Close the version spanning the instant; its remainder continues with the new values.
                var end = version.ValidToUtc;
                version.ValidToUtc = start;
                storage.Add(Copy(patched, start, end, now));
            }
            else
            {
                storage.Remove(version);
                storage.Add(Copy(patched, version.ValidFromUtc, version.ValidToUtc, now));
            }
        }
        if (!changed) return false;
        StatisticsRecomputeScheduler.All(storage, RecomputeReason.Definition,
            new RecomputeCause(RecomputeJobTrigger.StatisticsConfiguration, after.StatisticsItemConfigId), from);
        return true;
    }

    /// <summary>
    /// Applies a configuration edit as the admin API does. With <paramref name="effectiveFrom"/>, or
    /// <paramref name="allHistory"/> for the start of history, every value of the configuration itself (bounds, course
    /// points, Multi parent, repetitions and session-best retention) is set in every version from that instant, so a
    /// dated edit can also bring earlier versions back to the current values; the item's values in each version stay.
    /// Without either, changed course points (start, end, required checkpoints and their
    /// layout) apply to all history, because they define what an entry measures: an entry that skipped a required
    /// checkpoint must not count before the edit either, also when its passings are replayed later. Every other
    /// changed value (duration bounds, Multi parent, repetitions and session-best retention) applies from <paramref name="now"/>.
    /// Saves between the two steps, so call it inside the caller's transaction.
    /// </summary>
    public static async Task<bool> ApplyEditAsync(StatisticsDbContext storage, StatisticsConfigVersion before,
        StatisticsConfigVersion after, DateTime? effectiveFrom, DateTime now, CancellationToken cancellationToken,
        bool allHistory = false)
    {
        if (allHistory && effectiveFrom is not null)
            throw new ArgumentException("An edit applies either to all history or from an instant.", nameof(allHistory));
        if (allHistory || effectiveFrom is not null)
            return await ApplyFromAsync(storage, before, after, effectiveFrom, now, cancellationToken, StatisticsValueScope.Configuration);
        var course = WithCoursePoints(before, after);
        var changed = await ApplyFromAsync(storage, before, course, null, now, cancellationToken);
        // ApplyFromAsync reads the stored versions, so the all-history step must be saved before the next one.
        if (changed) await storage.SaveChangesAsync(cancellationToken);
        return await ApplyFromAsync(storage, course, after, now, now, cancellationToken) | changed;
    }

    /// <summary><paramref name="before"/> with the course points of <paramref name="after"/>.</summary>
    private static StatisticsConfigVersion WithCoursePoints(StatisticsConfigVersion before, StatisticsConfigVersion after)
    {
        return new StatisticsConfigVersion
        {
            StatisticsItemConfigId = before.StatisticsItemConfigId,
            StatisticsItemId = before.StatisticsItemId,
            Distance = before.Distance,
            DistanceMode = before.DistanceMode,
            ItemMinDuration = before.ItemMinDuration,
            ItemMaxDuration = before.ItemMaxDuration,
            MinDuration = before.MinDuration,
            MaxDuration = before.MaxDuration,
            CoursePointStart = after.CoursePointStart,
            CoursePointEnd = after.CoursePointEnd,
            RequiredCourseLayoutId = after.RequiredCourseLayoutId,
            RequiredCoursePointIds = after.RequiredCoursePointIds.ToArray(),
            RequiredCoursePointsMatch = after.RequiredCoursePointsMatch,
            ParentConfigId = before.ParentConfigId,
            Repetitions = before.Repetitions,
            SetBestOnly = before.SetBestOnly
        };
    }

    /// <summary>
    /// Applies an item edit to every configuration of the item from <paramref name="from"/> onward.
    /// <paramref name="before"/> is the item as it was; the tracked <paramref name="item"/> holds the new values.
    /// With <paramref name="overwrite"/> the item's distance, mode and bounds are set in every version from that
    /// instant, not only the values that changed.
    /// </summary>
    public static async Task<bool> ApplyItemFromAsync(StatisticsDbContext storage, StatisticsItem before, StatisticsItem item,
        DateTime? from, DateTime now, CancellationToken cancellationToken, bool overwrite = false)
    {
        var configs = await storage.Set<StatisticsItemConfig>().Where(c => c.StatisticsItemId == item.Id).ToListAsync(cancellationToken);
        var changed = false;
        foreach (var config in configs)
            changed |= await ApplyFromAsync(storage, Snapshot(before, config), Snapshot(item, config), from, now, cancellationToken,
                overwrite ? StatisticsValueScope.Item : StatisticsValueScope.None);
        return changed;
    }

    /// <summary>A detached copy of an item's current values, for <see cref="ApplyItemFromAsync"/>.</summary>
    public static StatisticsItem Detach(StatisticsItem item) => new()
    {
        Id = item.Id, Name = item.Name, Description = item.Description, Distance = item.Distance,
        DistanceMode = item.DistanceMode, MinDuration = item.MinDuration, MaxDuration = item.MaxDuration
    };

    /// <summary>The version as a transient Simple configuration with its item, for derivation. The keys are the
    /// configuration's and the item's <c>Key</c>, which derived entries store.</summary>
    public static SimpleStatisticsItemConfig ToSimpleConfig(this StatisticsConfigVersion version, int configKey, int itemKey) => new()
    {
        Id = version.StatisticsItemConfigId,
        Key = configKey,
        StatisticsItemId = version.StatisticsItemId,
        StatisticsItem = Item(version, itemKey),
        MinDuration = version.MinDuration,
        MaxDuration = version.MaxDuration,
        CoursePointStart = version.CoursePointStart,
        CoursePointEnd = version.CoursePointEnd,
        RequiredCourseLayoutId = version.RequiredCourseLayoutId,
        RequiredCoursePointIds = version.RequiredCoursePointIds,
        RequiredCoursePointsMatch = version.RequiredCoursePointsMatch
    };

    /// <summary>The version as a transient Multi configuration with its item and its parent's key, for derivation.</summary>
    public static MultiStatisticsItemConfig ToMultiConfig(this StatisticsConfigVersion version, int configKey, int itemKey,
        int parentConfigKey) => new()
    {
        Id = version.StatisticsItemConfigId,
        Key = configKey,
        StatisticsItemId = version.StatisticsItemId,
        StatisticsItem = Item(version, itemKey),
        MinDuration = version.MinDuration,
        MaxDuration = version.MaxDuration,
        ParentConfig = new() { Id = version.ParentConfigId ?? Guid.Empty, Key = parentConfigKey, StatisticsItem = null! },
        ParentConfigId = version.ParentConfigId ?? Guid.Empty,
        Repetitions = version.Repetitions ?? 0,
        SetBestOnly = version.SetBestOnly
    };

    public static StatisticsDurationBounds Bounds(this StatisticsConfigVersion version) =>
        StatisticsDurationBounds.Effective(version.ItemMinDuration, version.ItemMaxDuration, version.MinDuration, version.MaxDuration);

    private static StatisticsItem Item(StatisticsConfigVersion version, int key) => new()
    {
        Id = version.StatisticsItemId,
        Key = key,
        Distance = version.Distance,
        DistanceMode = version.DistanceMode,
        MinDuration = version.ItemMinDuration,
        MaxDuration = version.ItemMaxDuration
    };

    private static bool SameValues(StatisticsConfigVersion a, StatisticsConfigVersion b) =>
        a.Distance.Equals(b.Distance) && a.DistanceMode == b.DistanceMode && a.ItemMinDuration == b.ItemMinDuration
        && a.ItemMaxDuration == b.ItemMaxDuration && a.MinDuration == b.MinDuration && a.MaxDuration == b.MaxDuration
        && a.CoursePointStart == b.CoursePointStart && a.CoursePointEnd == b.CoursePointEnd
        && a.RequiredCourseLayoutId == b.RequiredCourseLayoutId && a.RequiredCoursePointIds.SequenceEqual(b.RequiredCoursePointIds)
        && a.RequiredCoursePointsMatch == b.RequiredCoursePointsMatch
        && a.ParentConfigId == b.ParentConfigId && a.Repetitions == b.Repetitions && a.SetBestOnly == b.SetBestOnly && a.StatisticsItemId == b.StatisticsItemId;

    /// <summary>
    /// <paramref name="version"/> with every value that differs between before and after set to after's, and every
    /// value in <paramref name="overwrite"/> set to after's.
    /// </summary>
    private static StatisticsConfigVersion Patch(StatisticsConfigVersion version, StatisticsConfigVersion before, StatisticsConfigVersion after,
        StatisticsValueScope overwrite)
    {
        var item = overwrite.HasFlag(StatisticsValueScope.Item);
        var own = overwrite.HasFlag(StatisticsValueScope.Configuration);
        T Pick<T>(T current, T was, T now, bool force) => force || !EqualityComparer<T>.Default.Equals(was, now) ? now : current;
        var points = !own && before.RequiredCourseLayoutId == after.RequiredCourseLayoutId
            && before.RequiredCoursePointIds.SequenceEqual(after.RequiredCoursePointIds)
            && before.RequiredCoursePointsMatch == after.RequiredCoursePointsMatch;
        return new StatisticsConfigVersion
        {
            StatisticsItemConfigId = version.StatisticsItemConfigId,
            StatisticsItemId = Pick(version.StatisticsItemId, before.StatisticsItemId, after.StatisticsItemId, false),
            Distance = Pick(version.Distance, before.Distance, after.Distance, item),
            DistanceMode = Pick(version.DistanceMode, before.DistanceMode, after.DistanceMode, item),
            ItemMinDuration = Pick(version.ItemMinDuration, before.ItemMinDuration, after.ItemMinDuration, item),
            ItemMaxDuration = Pick(version.ItemMaxDuration, before.ItemMaxDuration, after.ItemMaxDuration, item),
            MinDuration = Pick(version.MinDuration, before.MinDuration, after.MinDuration, own),
            MaxDuration = Pick(version.MaxDuration, before.MaxDuration, after.MaxDuration, own),
            CoursePointStart = Pick(version.CoursePointStart, before.CoursePointStart, after.CoursePointStart, own),
            CoursePointEnd = Pick(version.CoursePointEnd, before.CoursePointEnd, after.CoursePointEnd, own),
            // Required checkpoints, their layout and match are validated together, so they change together.
            RequiredCourseLayoutId = points ? version.RequiredCourseLayoutId : after.RequiredCourseLayoutId,
            RequiredCoursePointIds = points ? version.RequiredCoursePointIds : after.RequiredCoursePointIds.ToArray(),
            RequiredCoursePointsMatch = points ? version.RequiredCoursePointsMatch : after.RequiredCoursePointsMatch,
            ParentConfigId = Pick(version.ParentConfigId, before.ParentConfigId, after.ParentConfigId, own),
            Repetitions = Pick(version.Repetitions, before.Repetitions, after.Repetitions, own),
            SetBestOnly = Pick(version.SetBestOnly, before.SetBestOnly, after.SetBestOnly, own)
        };
    }

    private static StatisticsConfigVersion Copy(StatisticsConfigVersion values, DateTime? from, DateTime? to, DateTime now) => new()
    {
        Id = Guid.NewGuid(),
        StatisticsItemConfigId = values.StatisticsItemConfigId,
        StatisticsItemId = values.StatisticsItemId,
        ValidFromUtc = from,
        ValidToUtc = to,
        CreatedAtUtc = now,
        Distance = values.Distance,
        DistanceMode = values.DistanceMode,
        ItemMinDuration = values.ItemMinDuration,
        ItemMaxDuration = values.ItemMaxDuration,
        MinDuration = values.MinDuration,
        MaxDuration = values.MaxDuration,
        CoursePointStart = values.CoursePointStart,
        CoursePointEnd = values.CoursePointEnd,
        RequiredCourseLayoutId = values.RequiredCourseLayoutId,
        RequiredCoursePointIds = values.RequiredCoursePointIds.ToArray(),
        RequiredCoursePointsMatch = values.RequiredCoursePointsMatch,
        ParentConfigId = values.ParentConfigId,
        Repetitions = values.Repetitions,
        SetBestOnly = values.SetBestOnly
    };

    /// <summary>UTC at the persisted microsecond, so a version boundary and its recompute range match the stored row.</summary>
    private static DateTime? Utc(DateTime? value) =>
        value is { } time
            ? StatisticsStoragePrecision.Timestamp(DateTime.SpecifyKind(time.Kind == DateTimeKind.Local ? time.ToUniversalTime() : time, DateTimeKind.Utc))
            : null;
}

/// <summary>Which values a dated edit sets in every version it reaches, also where they did not change.</summary>
[Flags]
public enum StatisticsValueScope
{
    None = 0,
    /// <summary>The item's distance, distance mode and duration bounds.</summary>
    Item = 1,
    /// <summary>The configuration's own bounds, course points, Multi parent, repetitions and session-best retention.</summary>
    Configuration = 2
}
