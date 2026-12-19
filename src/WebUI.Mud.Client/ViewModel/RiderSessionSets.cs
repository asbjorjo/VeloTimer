using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.ViewModel;

/// <summary>Set helpers for the session page. The sets come from Statistics (<c>sessions/{id}/sets</c>), worked out from all
/// the session's samples, so the page reads a set's samples only when it is opened (docs/rider-sessions-plan.md, phase 5).</summary>
public static class RiderSessionSets
{
    public static TimeSpan Duration(this RiderSessionSetDTO set) => set.End - set.Start;

    public static double? AverageSpeed(this RiderSessionSetDTO set) =>
        set.Duration() > TimeSpan.Zero ? set.DistanceMetres / set.Duration().TotalSeconds : null;

    /// <summary>Whether the result was ridden wholly inside this set.</summary>
    public static bool Contains(this RiderSessionSetDTO set, RiderSessionEntryDTO entry) => entry.TimeStart >= set.Start && entry.TimeEnd <= set.End;

    /// <summary>The best valid result per item ridden wholly inside the set, in <paramref name="itemOrder"/>.</summary>
    public static IReadOnlyList<RiderSessionEntryDTO> Bests(RiderSessionSetDTO set, IEnumerable<RiderSessionEntryDTO> entries,
        IReadOnlyList<Guid> itemOrder) =>
        entries.Where(e => e.IsValid && itemOrder.Contains(e.StatisticsItemId) && set.Contains(e))
            .GroupBy(e => e.StatisticsItemId)
            .Select(g => g.OrderBy(e => e.Duration).ThenBy(e => e.TimeEnd).ThenBy(e => e.Id).First())
            .OrderBy(e => itemOrder.ToList().IndexOf(e.StatisticsItemId))
            .ToList();

    /// <summary>
    /// The results of each set, in set order: a result belongs to the last set that started at or before it finished, so
    /// every result lands in exactly one set, even a long one that started before a break. Results ending before the first
    /// set belong to the first.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<RiderSessionEntryDTO>> EntriesBySet(IReadOnlyList<RiderSessionSetDTO> sets,
        IEnumerable<RiderSessionEntryDTO> entries)
    {
        var bySet = sets.Select(_ => new List<RiderSessionEntryDTO>()).ToArray();
        if (bySet.Length == 0) return bySet;
        foreach (var entry in entries.OrderBy(e => e.TimeEnd).ThenBy(e => e.Id))
        {
            var index = bySet.Length - 1;
            while (index > 0 && sets[index].Start > entry.TimeEnd) index--;
            bySet[index].Add(entry);
        }
        return bySet;
    }
}
