using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Client.Conditions;

/// <summary>
/// A race to predict (api/race-pace-contract.md). Values are SI. <see cref="Air"/> null is the track's average.
/// </summary>
/// <param name="Start">One of <see cref="RaceStarts"/>; null lets the rider's efforts decide.</param>
/// <param name="TrackId">The facility raced at; null for a track VeloTime does not have, which <paramref name="LapMetres"/> describes.</param>
/// <param name="Target">Seconds to make the schedule for instead of the expected time.</param>
public sealed record RacePaceRequest(Guid StatisticsItemId, string? Start = null, Guid? TrackId = null, double? LapMetres = null,
    double? Target = null, IReadOnlyList<Guid>? Include = null, IReadOnlyList<Guid>? Exclude = null, RiderConditionsReference? Air = null);

/// <summary>Race pace for the signed-in rider, or, with a <c>riderId</c>, a coached rider.</summary>
public interface IRacePaceService
{
    Task<RacePaceDTO> GetAsync(Guid? riderId, RacePaceRequest request, CancellationToken cancellationToken = default);
    /// <summary>The best result of each session of the last year, newest first, to mark races in.</summary>
    Task<RaceEffortsDTO> GetRaceEffortsAsync(Guid? riderId, Guid statisticsItemId, CancellationToken cancellationToken = default);
    /// <summary>Marks a result as raced, or removes the mark.</summary>
    Task SetRaceEffortAsync(Guid? riderId, Guid statisticsItemId, Guid entryId, bool raced, CancellationToken cancellationToken = default);
}

/// <summary>Shared routes for the BFF and its browser client.</summary>
public static class RacePaceRoutes
{
    /// <summary>The distances the prediction covers.</summary>
    public static bool Covers(RiderPersonalBestDTO item) => !item.RankBySpeed && item.ItemDistanceMetres is >= 1000 and <= 5000;

    public static string Url(Guid? riderId, RacePaceRequest request)
    {
        var parts = new List<string>();
        if (request.Start is { } start) parts.Add($"start={start}");
        if (request.TrackId is { } track) parts.Add($"trackId={track:D}");
        if (request.LapMetres is { } lap) parts.Add($"lapMetres={lap.ToString("R", CultureInfo.InvariantCulture)}");
        if (request.Target is { } target) parts.Add($"target={target.ToString("R", CultureInfo.InvariantCulture)}");
        parts.AddRange((request.Include ?? []).Select(id => $"include={id:D}"));
        parts.AddRange((request.Exclude ?? []).Select(id => $"exclude={id:D}"));
        var query = string.Join('&', parts) + (request.Air?.Query() ?? "");
        return $"{RiderSessionRoutes.Root(riderId)}/items/{request.StatisticsItemId:D}/race-pace"
            + (query.Length == 0 ? "" : "?" + query.TrimStart('&'));
    }

    public static string ListUrl(Guid? riderId, Guid statisticsItemId) =>
        $"{RiderSessionRoutes.Root(riderId)}/items/{statisticsItemId:D}/race-efforts";

    public static string MarkUrl(Guid? riderId, Guid statisticsItemId, Guid entryId) => $"{ListUrl(riderId, statisticsItemId)}/{entryId:D}";

    /// <summary>The Race pace page, for the signed-in rider or, under <c>/coach/riders/{id}</c>, a coached rider.</summary>
    public static string Page(Guid? riderId) => riderId is { } rider ? $"{RiderRoutes.CoachRider(rider)}/race-pace" : RiderRoutes.RacePace;
}

/// <summary>Race pace from the WebUI host.</summary>
public sealed class RacePaceHttpService(HttpClient httpClient) : IRacePaceService
{
    public async Task<RacePaceDTO> GetAsync(Guid? riderId, RacePaceRequest request, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RacePaceDTO>(RacePaceRoutes.Url(riderId, request), cancellationToken)
            ?? throw new HttpRequestException("No race pace.", null, HttpStatusCode.BadGateway);

    public async Task<RaceEffortsDTO> GetRaceEffortsAsync(Guid? riderId, Guid statisticsItemId, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RaceEffortsDTO>(RacePaceRoutes.ListUrl(riderId, statisticsItemId), cancellationToken)
            ?? throw new HttpRequestException("No race efforts.", null, HttpStatusCode.BadGateway);

    public async Task SetRaceEffortAsync(Guid? riderId, Guid statisticsItemId, Guid entryId, bool raced, CancellationToken cancellationToken = default)
    {
        var url = RacePaceRoutes.MarkUrl(riderId, statisticsItemId, entryId);
        using var response = raced
            ? await httpClient.PutAsync(url, null, cancellationToken)
            : await httpClient.DeleteAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}

/// <summary>Race times as people say them: to a tenth, since a prediction is no better than that.</summary>
public static class RacePaceFormat
{
    /// <summary>"4:53.8".</summary>
    public static string Time(TimeSpan time)
    {
        var tenths = Tenths(time);
        return $"{tenths / 600}:{(tenths / 10 % 60).ToString("00", CultureInfo.InvariantCulture)}.{tenths % 10}";
    }

    /// <summary>A lap: "18.1", or "1:02.3" from a minute.</summary>
    public static string Lap(TimeSpan time) => Tenths(time) is var tenths && tenths < 600 ? $"{tenths / 10}.{tenths % 10}" : Time(time);

    /// <summary>Seconds from "4:53.8", "4:53,8" or "293.8"; null when it is not a time.</summary>
    public static double? Parse(string? text)
    {
        var parts = (text ?? "").Trim().Replace(',', '.').Split(':');
        if (parts.Length is < 1 or > 2 || !Number(parts[^1], out var seconds)) return null;
        if (parts.Length == 1) return seconds;
        return seconds < 60 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) ? minutes * 60 + seconds : null;

        static bool Number(string value, out double number) =>
            double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number);
    }

    private static long Tenths(TimeSpan time) => (long)Math.Round(time.TotalSeconds * 10, MidpointRounding.AwayFromZero);
}
