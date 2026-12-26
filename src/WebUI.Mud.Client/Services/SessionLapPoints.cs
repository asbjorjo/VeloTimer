using System.Globalization;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>A timed course point laps of an exported session can start at.</summary>
/// <param name="IsLapLine">The layout's lap line, where laps start by default.</param>
public sealed record SessionLapPointView(Guid Id, string Name, bool IsLapLine);

/// <summary>The lap points of an exported session (api/export-contract.md "Laps").</summary>
public static class SessionLapPoints
{
    public const string QueryName = "lap";
    public const int Maximum = VeloTime.Module.Export.Interface.ExportLimits.MaximumLapPoints;
    public static readonly string Invalid = $"Choose at most {Maximum} course points.";

    public static bool IsValid(IReadOnlyCollection<Guid>? points) =>
        points is null || points.Count <= Maximum && !points.Contains(Guid.Empty);

    /// <summary>What to ask the export for: nothing (the default) when only the lap line is chosen or nothing is, else the
    /// chosen points in course order.</summary>
    public static IReadOnlyList<Guid> Request(IReadOnlyList<SessionLapPointView> points, IReadOnlyCollection<Guid> chosen) =>
        points.All(point => point.IsLapLine == chosen.Contains(point.Id))
            ? []
            : points.Where(point => chosen.Contains(point.Id)).Select(point => point.Id).ToList();

    /// <summary>What a session page starts with: the rider's saved points that can be chosen here, or the lap line when none
    /// can (as the export does with points a session never passed).</summary>
    public static IReadOnlyList<Guid> Start(IReadOnlyList<SessionLapPointView> points, IReadOnlyCollection<Guid> saved)
    {
        var known = points.Where(point => saved.Contains(point.Id)).Select(point => point.Id).ToList();
        return known.Count > 0 ? known : points.Where(point => point.IsLapLine).Select(point => point.Id).ToList();
    }

    public static string Url(Guid facilityId, DateTimeOffset at) =>
        $"api/facilities/{facilityId:D}/lap-points?at={Uri.EscapeDataString(at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))}";
}
