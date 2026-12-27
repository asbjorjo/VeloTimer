using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Model;
using VeloTime.Module.Challenges.Storage;

namespace VeloTime.Module.Challenges.Service;

/// <summary>The ranked list of a challenge with names, for admins, riders and info screens alike.</summary>
internal static class ChallengeRanking
{
    public static async Task<ChallengeStandingsDTO> ReadAsync(ChallengesDbContext db, IChallengeScoreSource scores, Challenge challenge, CancellationToken ct,
        int maximumRows = ChallengeLimits.MaximumStandingRows)
    {
        var isFinal = challenge.Status == ChallengeStatus.Final;
        IQueryable<ChallengeStanding> standing = isFinal ? db.Results.AsNoTracking() : db.Scores.AsNoTracking();
        standing = standing.Where(s => s.ChallengeId == challenge.Id);
        var count = await standing.CountAsync(ct);
        if (challenge is { TeamRule: not null, TeamsOnly: true })
            return new(isFinal, challenge.StandingsAtUtc is { } read ? Utc(read) : null, count, 0, []);
        var rows = await standing.Where(s => s.Rank != null).OrderBy(s => s.Rank).ThenBy(s => s.UserId)
            .Take(maximumRows).ToListAsync(ct);
        var ranked = await standing.CountAsync(s => s.Rank != null, ct);
        var names = await NamesAsync(scores, rows.Select(r => r.UserId), ct);
        // Someone who went private after the result was frozen drops out of the list, and keeps the trophies.
        var listed = rows.Where(r => names.TryGetValue(r.UserId, out var name) && name.IsPublic).ToList();
        return new(isFinal, challenge.StandingsAtUtc is { } at ? Utc(at) : null, count, count - ranked + (rows.Count - listed.Count),
            listed.Select(r => new ChallengeStandingRowDTO(r.Rank!.Value, r.UserId, names[r.UserId].Name, r.Score, r.Laps, r.DistanceMetres,
                r.ResultAtUtc is { } result ? Utc(result) : null, r.GoalLevel))
                .OrderBy(r => r.Rank).ThenBy(r => r.RiderName, StringComparer.Ordinal).ThenBy(r => r.RiderId).ToList());
    }

    public static async Task<IReadOnlyDictionary<Guid, RiderName>> NamesAsync(IChallengeScoreSource scores, IEnumerable<Guid> riders, CancellationToken ct)
    {
        var ids = riders.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, RiderName>();
        try { return await scores.NamesAsync(ids, ct); }
        catch (ChallengeSourceException) { throw new ChallengeException(503, ChallengeErrorCodes.DependencyUnavailable); }
    }

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
