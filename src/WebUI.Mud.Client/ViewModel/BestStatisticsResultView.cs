namespace VeloTime.WebUI.Mud.Client.ViewModel;

public sealed record BestStatisticsResultView(
    Guid Id,
    string StatisticsItemName,
    string ProfileName,
    string FacilityName,
    TimeSpan Duration,
    double Speed,
    double? ItemDistanceMetres = null,
    bool IsLapItem = false)
{
    /// <summary>Lists of best results in the standard item order: the lap first, then by increasing distance.</summary>
    public static IReadOnlyList<BestStatisticsResultView> Sort(IEnumerable<BestStatisticsResultView> results) =>
        StatisticsItemOrder.Sort(results, result => result.StatisticsItemName, result => result.ItemDistanceMetres, result => result.IsLapItem).ToList();
}
