using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

internal static class ActivityEndpoints
{
    /// <summary>A rider counts as on track when their latest passing is this recent.</summary>
    internal static readonly TimeSpan ActiveWindow = TimeSpan.FromMinutes(2);

    internal static void MapActivityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/activity", GetActivity)
            .AllowAnonymous()
            .WithName("GetActivitySummary")
            .WithSummary("Count public riding sessions, riders and distance in a time range, and riders on track now; distance is in metres")
            .ProducesProblem(400).ProducesProblem(402);
    }

    private static async Task<Results<Ok<ActivitySummaryDTO>, ProblemHttpResult>> GetActivity(
        HttpContext http, StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken,
        DateTimeOffset from, DateTimeOffset? to = null, Guid? facilityId = null, string? sport = null)
    {
        if (!SportFilter.TryParse(sport, out var selected)) return SportFilter.UnknownSport();
        var now = (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        var end = to ?? now;
        if (facilityId == Guid.Empty || from >= end || end - from > TimeSpan.FromDays(31))
            return TypedResults.Problem(detail: "Provide a nonempty facility ID and a time range of at most 31 days with from before to.", statusCode: 400);

        var start = from.UtcDateTime;
        var stop = end.UtcDateTime;
        var activeSince = (now - ActiveWindow).UtcDateTime;
        var sessions = storage.Set<RidingSession>().AsNoTracking()
            .Where(session => session.TimeEnd >= start && session.TimeStart < stop)
            .Where(session => session.StatsProfileUserId != null && storage.Set<StatsProfile>()
                .Any(profile => profile.UserId == session.StatsProfileUserId && profile.IsPublic));
        var visible = await gate.ScopeAsync(cancellationToken);
        if (facilityId is { } single && !visible.Allows(single)) return FacilityInactive.Problem();
        if (facilityId.HasValue)
            sessions = sessions.Where(session => session.FacilityId == facilityId.Value);
        // Across facilities, a sport counts the sessions ridden in it (each session records its sport).
        else if (selected is { } only)
            sessions = sessions.Where(session => session.SportType == only);
        sessions = sessions.Visible(visible);

        var rows = await sessions
            .Select(session => new { session.StatsProfileUserId, session.TimeEnd, session.DistanceMetres })
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(new ActivitySummaryDTO(
            rows.Count,
            rows.Select(row => row.StatsProfileUserId).Distinct().Count(),
            rows.Where(row => row.TimeEnd >= activeSince).Select(row => row.StatsProfileUserId).Distinct().Count(),
            rows.Sum(row => row.DistanceMetres),
            ActiveWindow,
            now));
    }
}
