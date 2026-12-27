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
        var goal = won.FirstOrDefault(t => t.Kind == ChallengeTrophyKind.Goal)?.Level;
        var several = won.Count > 1;
        var english = (place, goal) switch
        {
            ({ } p, { } g) => $"You took {EnglishPlaces[p - 1]} place and reached goal {g}",
            ({ } p, null) => $"You took {EnglishPlaces[p - 1]} place",
            _ => $"You reached goal {goal}"
        };
        var norwegian = (place, goal) switch
        {
            ({ } p, { } g) => $"Du tok {NorwegianPlaces[p - 1]}plassen og nådde mål {g}",
            ({ } p, null) => $"Du tok {NorwegianPlaces[p - 1]}plassen",
            _ => $"Du nådde mål {goal}"
        };
        return (
            (several ? "You won two trophies" : "You won a trophy",
                $"{english} in the challenge “{won[0].EnglishName}”. {(several ? "The trophies are" : "The trophy is")} on your Trophies page."),
            (several ? "Du har vunnet to trofeer" : "Du har vunnet et trofé",
                $"{norwegian} i utfordringen «{won[0].NorwegianName}». Du finner {(several ? "trofeene" : "trofeet")} på siden Trofeer."));
    }
}
