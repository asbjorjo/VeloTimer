using System.Globalization;
using System.Text;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// A rider's session results as CSV for their own logs: one row per result in time order, times as UTC ISO 8601 and
/// quantities in SI units named in the header, so spreadsheets read them the same in every locale.
/// </summary>
public static class RiderSessionCsv
{
    public const string Header = "item,time_start_utc,time_end_utc,duration_s,speed_m_per_s,distance_m,valid,invalid_reason,session_best";

    public static string Write(RiderSessionDetailDTO session, IEnumerable<RiderSessionEntryDTO> entries)
    {
        var names = session.Bests.ToDictionary(b => b.StatisticsItemId, b => b.Name);
        var bests = session.Bests.Where(b => b.BestEntryId.HasValue).Select(b => b.BestEntryId!.Value).ToHashSet();
        var csv = new StringBuilder(Header).Append("\r\n");
        foreach (var entry in entries.OrderBy(e => e.TimeEnd).ThenBy(e => e.TimeStart).ThenBy(e => e.Id))
        {
            csv.AppendJoin(',',
                Field(names.GetValueOrDefault(entry.StatisticsItemId, entry.StatisticsItemId.ToString("D"))),
                Time(entry.TimeStart),
                Time(entry.TimeEnd),
                Number(entry.Duration.TotalSeconds),
                Number(entry.Speed),
                entry.DistanceMetres is { } metres ? Number(metres) : "",
                entry.IsValid ? "true" : "false",
                entry.InvalidReason?.ToString() ?? "",
                bests.Contains(entry.Id) ? "true" : "false").Append("\r\n");
        }
        return csv.ToString();
    }

    internal static string Time(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    internal static string Number(double value) => double.IsFinite(value) ? value.ToString("0.######", CultureInfo.InvariantCulture) : "";

    // Quote fields with separators or quotes, and neutralise leading formula characters (CSV injection).
    internal static string Field(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r') value = "'" + value;
        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }
}
