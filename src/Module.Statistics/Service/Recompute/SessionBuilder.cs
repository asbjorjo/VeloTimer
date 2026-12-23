using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.Module.Statistics.Model;

namespace VeloTime.Module.Statistics.Service.Recompute;

/// <summary>A passing fact with its facility and course point resolved at its own time.</summary>
public sealed record ResolvedPassing(Guid PassingId, Guid TransponderId, Guid TimingPointId, DateTime Time,
    Guid FacilityId, Guid CoursePointId);

/// <summary>
/// One transponder's maximal run of passings at one facility and in one sport, with no gap of the sport's session gap
/// or more. <see cref="Sport"/> holds the sport and its settings at the session's passings.
/// </summary>
public sealed record SessionPassings(Guid TransponderId, Guid FacilityId, IReadOnlyList<ResolvedPassing> Passings)
{
    public SportSettings Sport { get; init; } = SportSettings.Of(SportProfiles.DefaultSport);

    public Guid Id => DeterministicId.Session(Passings[0].PassingId);
    public DateTime Start => Passings[0].Time;
    public DateTime End => Passings[^1].Time;

    /// <summary>The stored row for this session, summarising the samples derived from it.</summary>
    public RidingSession ToRow(IReadOnlyCollection<Sample> samples) => new RidingSession
    {
        Id = Id,
        TransponderId = TransponderId,
        FacilityId = FacilityId,
        StartPassingId = Passings[0].PassingId,
        EndPassingId = Passings[^1].PassingId,
        TimeStart = Start,
        TimeEnd = End,
        PassingCount = Passings.Count,
        SportType = Sport.Sport,
        SessionGap = Sport.SessionGap
    }.Summarise(samples);
}

/// <summary>Why a fact or a derived candidate produced no row; counted, never fatal (plan §5.3).</summary>
public sealed record DerivationRejection(string Reason, DateTime Time, Guid? ConfigId = null);

/// <summary>The totals a session row keeps of its samples.</summary>
public static class RidingSessionTotals
{
    /// <summary>Sets the totals of <paramref name="session"/> to those of <paramref name="samples"/>.</summary>
    public static RidingSession Summarise(this RidingSession session, IReadOnlyCollection<Sample> samples)
    {
        session.SampleCount = samples.Count;
        session.DistanceMetres = samples.Sum(s => s.Distance);
        session.MovingTime = samples.Where(s => s.Duration < SessionBuilder.MovingPause)
            .Aggregate(TimeSpan.Zero, (sum, s) => sum + s.Duration);
        session.MaxSpeed = samples.Count == 0 ? 0 : samples.Max(s => s.Speed);
        return session;
    }
}

/// <summary>Pure session and sample construction over facts (plan §3.2, §5.2).</summary>
public static class SessionBuilder
{
    public static readonly TimeSpan DefaultSessionGap = TimeSpan.FromHours(1);

    /// <summary>A sample at least this long is a pause, not riding, and is left out of moving time.</summary>
    public static readonly TimeSpan MovingPause = TimeSpan.FromMinutes(2);

    /// <summary>The deterministic processing order: time, then passing ID.</summary>
    public static IOrderedEnumerable<T> InEventOrder<T>(IEnumerable<T> items, Func<T, DateTime> time, Func<T, Guid> id) =>
        items.OrderBy(time).ThenBy(id);

    /// <summary>
    /// Splits resolved passings into sessions per (transponder, facility). Passings at the same instant
    /// on the same timing point count as one (the lowest ID wins). Consecutive passings at least
    /// <paramref name="gap"/> apart start a new session.
    /// </summary>
    public static IReadOnlyList<SessionPassings> Sessions(IEnumerable<ResolvedPassing> passings, TimeSpan gap)
    {
        if (gap <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(gap));
        var settings = SportSettings.Of(SportProfiles.DefaultSport, gap);
        return Sessions(passings, (_, _) => settings);
    }

    /// <summary>
    /// Splits resolved passings into sessions per (transponder, facility) with each facility's sport at the passings'
    /// time (<paramref name="sportAt"/>). The gap that ends a session is the one in effect at its previous passing, so
    /// any processing order gives the same sessions; a change of sport between two passings always ends the session,
    /// so every session has exactly one sport.
    /// </summary>
    public static IReadOnlyList<SessionPassings> Sessions(IEnumerable<ResolvedPassing> passings,
        Func<Guid, DateTime, SportSettings> sportAt)
    {
        var sessions = new List<SessionPassings>();
        foreach (var stream in passings.GroupBy(p => (p.TransponderId, p.FacilityId)).OrderBy(g => g.Key.TransponderId).ThenBy(g => g.Key.FacilityId))
        {
            var current = new List<ResolvedPassing>();
            SportSettings? currentSport = null;
            foreach (var passing in InEventOrder(stream, p => p.Time, p => p.PassingId))
            {
                var sport = sportAt(stream.Key.FacilityId, passing.Time);
                if (sport.SessionGap <= TimeSpan.Zero) throw new InvalidOperationException("A session gap must be positive.");
                if (current.Count > 0)
                {
                    var previous = current[^1];
                    if (previous.Time == passing.Time && previous.TimingPointId == passing.TimingPointId) continue;
                    if (passing.Time - previous.Time >= currentSport!.SessionGap || sport.Sport != currentSport.Sport)
                    {
                        sessions.Add(new(stream.Key.TransponderId, stream.Key.FacilityId, current) { Sport = currentSport });
                        current = [];
                    }
                }
                current.Add(passing);
                currentSport = sport;
            }
            if (current.Count > 0) sessions.Add(new(stream.Key.TransponderId, stream.Key.FacilityId, current) { Sport = currentSport! });
        }
        return sessions;
    }

    /// <summary>
    /// One sample per pair of consecutive passings. A zero-duration pair (equal instants at different
    /// loops) and a pair whose distance the layout cannot resolve produce no sample. <paramref name="facilityKey"/> is
    /// the <see cref="StatisticsFacility.Key"/> of the session's facility.
    /// </summary>
    public static IReadOnlyList<Sample> Samples(SessionPassings session, FacilityCourseHistory course, short facilityKey,
        ICollection<DerivationRejection>? rejections = null)
    {
        var samples = new List<Sample>();
        for (var i = 1; i < session.Passings.Count; i++)
        {
            var start = session.Passings[i - 1];
            var end = session.Passings[i];
            var duration = end.Time - start.Time;
            if (duration <= TimeSpan.Zero)
            {
                rejections?.Add(new("zero-duration sample", end.Time));
                continue;
            }
            // Each passing's course point was resolved at its own time; the layout geometry is the one in
            // effect when the rider entered the segment.
            var distance = course.ResolveDistance(start.CoursePointId, end.CoursePointId, start.Time);
            if (distance is null)
            {
                rejections?.Add(new("no compatible course layout", end.Time));
                continue;
            }
            samples.Add(new Sample
            {
                Id = DeterministicId.Sample(start.PassingId, end.PassingId),
                SessionId = session.Id,
                StartPassingId = start.PassingId,
                EndPassingId = end.PassingId,
                TransponderId = session.TransponderId,
                FacilityKey = facilityKey,
                CoursePointStartId = start.CoursePointId,
                CoursePointEndId = end.CoursePointId,
                TimeStart = start.Time,
                TimeEnd = end.Time,
                Duration = duration,
                Distance = distance.Distance,
                Speed = distance.Distance / duration.TotalSeconds,
                CourseLayoutId = distance.CourseLayoutId,
                ClosedLoopDistanceMetres = distance.ClosedLoopDistanceMetres
            });
        }
        return samples;
    }
}
