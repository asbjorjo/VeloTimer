using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Model;
using VeloTime.Module.Challenges.Storage;

namespace VeloTime.Module.Challenges.Service;

/// <summary>Sending the same <see cref="TrophyNotice.Id"/> again changes nothing.</summary>
public interface ITrophyNoticeSender
{
    Task SendAsync(TrophyNotice notice, CancellationToken cancellationToken);
}

public sealed record TrophyNotice(Guid Id, Guid UserId, DateTime AwardedAtUtc, (string Title, string Body) English, (string Title, string Body) Norwegian);

/// <summary>
/// Tells riders about their trophies: one notice for everything a rider won in a challenge. A notice that cannot be sent is
/// tried again until it is too old to be news.
/// </summary>
public sealed class TrophyNotices(ChallengesDbContext db, ITrophyNoticeSender sender, TimeProvider clock, ILogger<TrophyNotices> logger)
{
    /// <summary>How long the notice shows.</summary>
    public static readonly TimeSpan Duration = TimeSpan.FromDays(14);
    /// <summary>A notice taken by a worker is due again after this, whether the worker died or Notifications did not answer.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(7);

    private static readonly string[] EnglishPlaces = ["first", "second", "third"];
    private static readonly string[] NorwegianPlaces = ["første", "andre", "tredje"];
    // A rider can win one of each kind.
    private static readonly string[] EnglishCounts = ["two", "three", "four"];
    private static readonly string[] NorwegianCounts = ["to", "tre", "fire"];

    /// <summary>Sends one due notice. False when none is due.</summary>
    public async Task<bool> SendOneAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        // The first trophy of the rider in the challenge is taken with a lock; the notice then speaks for all of them.
        var taken = await db.Database.SqlQuery<Guid>($"""
            UPDATE challenges.trophy SET notice_due_at_utc = {now + RetryAfter}
            WHERE id = (
                SELECT id FROM challenges.trophy
                WHERE notice_due_at_utc <= {now}
                ORDER BY notice_due_at_utc, id
                LIMIT 1
                FOR UPDATE SKIP LOCKED)
            RETURNING id AS "Value"
            """).ToListAsync(ct);
        if (taken.Count == 0) return false;
        var key = await db.Trophies.AsNoTracking().Where(t => t.Id == taken[0]).Select(t => new { t.ChallengeId, t.UserId }).SingleAsync(ct);
        var won = db.Trophies.Where(t => t.ChallengeId == key.ChallengeId && t.UserId == key.UserId);
        var trophies = await won.AsNoTracking().OrderBy(t => t.Id).ToListAsync(ct);
        var kept = trophies.Where(t => t.WithdrawnAtUtc is null).ToList();
        if (kept.Count > 0 && now - trophies[0].AwardedAtUtc < GiveUpAfter)
        {
            var (english, norwegian) = Texts(kept);
            try
            {
                await sender.SendAsync(new(trophies[0].Id, key.UserId, trophies[0].AwardedAtUtc, english, norwegian), ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(e, "A trophy notice could not be sent; it is tried again in {Minutes} minutes.", RetryAfter.TotalMinutes);
                return true;
            }
        }
        await won.ExecuteUpdateAsync(set => set.SetProperty(t => t.NoticeDueAtUtc, (DateTime?)null), ct);
        return true;
    }

    private static ((string, string) English, (string, string) Norwegian) Texts(IReadOnlyList<Trophy> won)
    {
        var place = won.FirstOrDefault(t => t.Kind == ChallengeTrophyKind.Placement)?.Level;
        var team = won.FirstOrDefault(t => t.Kind == ChallengeTrophyKind.TeamPlacement);
        var together = won.FirstOrDefault(t => t.Kind == ChallengeTrophyKind.TeamGoal);
        var name = (team ?? together)?.TeamName;
        var goal = won.FirstOrDefault(t => t.Kind == ChallengeTrophyKind.Goal)?.Level;
        // What the team did comes last: it has another subject.
        var english = Join("and", place is { } p ? $"you took {EnglishPlaces[p - 1]} place" : null, goal is { } g ? $"{(place is null ? "you " : "")}reached goal {g}" : null,
            name is null ? null : $"your team {name} " + string.Join(" and ", new[] { team is null ? null : $"took {EnglishPlaces[team.Level - 1]} place", together is null ? null : $"reached goal {together.Level}" }.OfType<string>()));
        var norwegian = Join("og", place is { } q ? $"du tok {NorwegianPlaces[q - 1]}plassen" : null, goal is { } h ? $"{(place is null ? "du " : "")}nådde mål {h}" : null,
            name is null ? null : $"laget ditt {name} " + string.Join(" og ", new[] { team is null ? null : $"tok {NorwegianPlaces[team.Level - 1]}plassen", together is null ? null : $"nådde mål {together.Level}" }.OfType<string>()));
        var several = won.Count > 1;
        return (
            (several ? $"You won {EnglishCounts[won.Count - 2]} trophies" : "You won a trophy",
                $"{english} in the challenge “{won[0].EnglishName}”. {(several ? "The trophies are" : "The trophy is")} on your Trophies page."),
            (several ? $"Du har vunnet {NorwegianCounts[won.Count - 2]} trofeer" : "Du har vunnet et trofé",
                $"{norwegian} i utfordringen «{won[0].NorwegianName}». Du finner {(several ? "trofeene" : "trofeet")} på siden Trofeer."));
    }

    /// <summary>"A", "A and B" or "A, B and C", with a capital first.</summary>
    private static string Join(string and, params string?[] parts)
    {
        var said = parts.OfType<string>().ToList();
        var text = said.Count == 1 ? said[0] : $"{string.Join(", ", said.SkipLast(1))} {and} {said[^1]}";
        return char.ToUpperInvariant(text[0]) + text[1..];
    }
}
