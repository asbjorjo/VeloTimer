using Microsoft.AspNetCore.Http.HttpResults;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using VeloTime.Module.Common;
using VeloTime.Module.Facilities.Interface;
using VeloTime.Module.Facilities.Interface.Data;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Which facilities' timing data a caller may read (docs/facility-subscription-plan.md, phase 2): those with the
/// Website feature in effect, or every facility for a platform admin.
/// </summary>
public sealed class FacilityScope
{
    private readonly HashSet<Guid>? _visible;

    private FacilityScope(HashSet<Guid>? visible, string fingerprint)
    {
        _visible = visible;
        Fingerprint = fingerprint;
    }

    /// <summary>Every facility, for platform admins.</summary>
    public static FacilityScope All { get; } = new(null, "all");

    public static FacilityScope Of(IEnumerable<Guid> facilities)
    {
        var visible = facilities.ToHashSet();
        var ordered = string.Join(',', visible.Order().Select(id => id.ToString("N")));
        return new FacilityScope(visible, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ordered)))[..16]);
    }

    /// <summary>True for platform admins: no filter applies.</summary>
    public bool IsUnrestricted => _visible is null;

    /// <summary>The visible facilities, or null when <see cref="IsUnrestricted"/>. Usable in EF <c>Contains</c> filters.</summary>
    public IReadOnlyCollection<Guid>? Visible => _visible;

    /// <summary>A short stable value for cache keys, so cached results never cross visibility changes.</summary>
    public string Fingerprint { get; }

    public bool Allows(Guid facilityId) => _visible is null || _visible.Contains(facilityId);
}

/// <summary>
/// Resolves the <see cref="FacilityScope"/> for the current request once. Reads the shared visibility snapshot
/// (a stale copy while Facilities is down) and fails closed, hiding every facility, when no snapshot was ever read.
/// </summary>
internal sealed class FacilityGate(IFacilityVisibility visibility, IAccessSnapshotResolver access, IHttpContextAccessor http,
    TimeProvider clock, ILogger<FacilityGate> logger)
{
    private FacilityScope? _scope;

    public async Task<FacilityScope> ScopeAsync(CancellationToken cancellationToken) =>
        _scope ??= await ResolveAsync(http.HttpContext?.User, cancellationToken);

    /// <summary>Whether <paramref name="facilityId"/>'s data may be shown to the caller.</summary>
    public async Task<bool> AllowsAsync(Guid facilityId, CancellationToken cancellationToken) =>
        (await ScopeAsync(cancellationToken)).Allows(facilityId);

    /// <summary>A fresh scope for long-lived streams that re-check visibility while they run.</summary>
    public Task<FacilityScope> RecheckAsync(ClaimsPrincipal user, CancellationToken cancellationToken) =>
        ResolveAsync(user, cancellationToken);

    /// <summary>The scope for live reads of the current request: <see cref="ScopeAsync"/> plus the facilities whose
    /// live timing is switched off.</summary>
    public async Task<LiveScope> LiveScopeAsync(CancellationToken cancellationToken) =>
        await LiveAsync(await ScopeAsync(cancellationToken), cancellationToken);

    /// <summary>A fresh live scope for streams, read again on every refresh.</summary>
    public async Task<LiveScope> RecheckLiveAsync(ClaimsPrincipal user, CancellationToken cancellationToken) =>
        await LiveAsync(await ResolveAsync(user, cancellationToken), cancellationToken);

    /// <summary>Platform admins always see live times (owner decision 2026-12-05); everyone else skips facilities
    /// with live timing switched off.</summary>
    private async Task<LiveScope> LiveAsync(FacilityScope scope, CancellationToken cancellationToken) =>
        scope.IsUnrestricted ? LiveScope.All : new(scope, await LiveTimingOffAsync(cancellationToken));

    /// <summary>
    /// The facilities where a facility admin switched live timing off. When the snapshot cannot be read at all nothing
    /// is off: the facility scope already fails closed for everyone but platform admins.
    /// </summary>
    private async Task<IReadOnlySet<Guid>> LiveTimingOffAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await visibility.GetAsync(cancellationToken)).LiveTimingOffFacilities().ToHashSet();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Facility visibility could not be read; live timing switches are not applied until it can.");
            return new HashSet<Guid>();
        }
    }

    private async Task<FacilityScope> ResolveAsync(ClaimsPrincipal? user, CancellationToken cancellationToken)
    {
        if (await IsPlatformAdministratorAsync(user, cancellationToken)) return FacilityScope.All;
        try
        {
            return FacilityScope.Of(await visibility.VisibleFacilitiesAsync(FacilityFeatures.Website, clock, cancellationToken));
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Facility visibility could not be read; hiding every facility until it can.");
            return FacilityScope.Of([]);
        }
    }

    /// <summary>How far back a signed-out visitor may start a window: yesterday, with room for clocks and page loads around midnight.</summary>
    internal static readonly TimeSpan SignedOutReach = TimeSpan.FromDays(3);

    /// <summary>
    /// Whether the caller may ask who was best between <paramref name="from"/> and <paramref name="to"/>. A free window
    /// gives a result's exact time away (halve it until the result drops out), so signed-out visitors get only all time,
    /// or whole local days that started recently, open or up to a later midnight: what Today shows.
    /// </summary>
    public async Task<bool> AllowsWindowAsync(Guid? facilityId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken)
    {
        if (http.HttpContext is not { } context || !OutsideCallers.IsSignedOutOutside(context)) return true;
        if (from is null && to is null) return true;
        if (from is not { } start || start < clock.GetUtcNow() - SignedOutReach) return false;
        var zones = await DayZonesAsync(facilityId, cancellationToken);
        return zones.Any(zone => IsMidnight(start, zone) && (to is not { } end || IsMidnight(end, zone)));
    }

    private static bool IsMidnight(DateTimeOffset instant, TimeZoneInfo zone) =>
        RiderActivityEndpoints.Instant(TimeZoneInfo.ConvertTime(instant, zone).Date, zone) == instant;

    /// <summary>The zone days at <paramref name="facilityId"/> are counted in.</summary>
    public async Task<TimeZoneInfo> ZoneAsync(Guid facilityId, CancellationToken cancellationToken) => (await DayZonesAsync(facilityId, cancellationToken))[0];

    /// <summary>The zones days are counted in: the facility's own, or those of every visible facility.</summary>
    private async Task<IReadOnlyList<TimeZoneInfo>> DayZonesAsync(Guid? facilityId, CancellationToken cancellationToken)
    {
        IEnumerable<string?> ids = [];
        try
        {
            var now = clock.GetUtcNow();
            ids = (await visibility.GetAsync(cancellationToken)).Facilities
                .Where(entry => facilityId is { } id ? entry.FacilityId == id : entry.Has(FacilityFeatures.Website, now))
                .Select(entry => entry.TimeZone);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Facility visibility could not be read; days are counted in the default time zone.");
        }
        return ids.Select(id => FacilityTimeZone.IsValid(id) ? id! : FacilityTimeZone.Default)
            .DefaultIfEmpty(FacilityTimeZone.Default).Distinct(StringComparer.Ordinal).Select(TimeZoneInfo.FindSystemTimeZoneById).ToList();
    }

    private async Task<bool> IsPlatformAdministratorAsync(ClaimsPrincipal? user, CancellationToken cancellationToken)
    {
        if (user?.Identity?.IsAuthenticated != true) return false;
        try
        {
            return (await access.GetAsync(user, cancellationToken)).PlatformAdministrator;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Access snapshot could not be read; applying facility visibility.");
            return false;
        }
    }
}

/// <summary>The answer to a signed-out visitor who asks for a period that is not a recent whole day.</summary>
internal static class SignedOutWindow
{
    public static ProblemHttpResult Problem() => TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
        title: "Sign in to choose a period",
        detail: "Without a sign-in, ask for all time, or for whole days at the facility from yesterday on: from (and to, when given) at local midnight.");
}

/// <summary>What live reads may show: the facility scope, minus facilities whose live timing is switched off.</summary>
public sealed record LiveScope(FacilityScope Facilities, IReadOnlySet<Guid> LiveTimingOff)
{
    public static LiveScope All { get; } = new(FacilityScope.All, new HashSet<Guid>());
}

/// <summary>SQL filters that keep only rows from facilities in a <see cref="FacilityScope"/>.</summary>
internal static class FacilityScopeQueries
{
    public static IQueryable<VeloTime.Module.Statistics.Model.StatisticsEntry> Visible(
        this IQueryable<VeloTime.Module.Statistics.Model.StatisticsEntry> entries, FacilityScope scope) =>
        scope.Visible is { } visible ? entries.Where(entry => visible.Contains(entry.Facility.Id)) : entries;

    public static IQueryable<VeloTime.Module.Statistics.Model.RidingSession> Visible(
        this IQueryable<VeloTime.Module.Statistics.Model.RidingSession> sessions, FacilityScope scope) =>
        scope.Visible is { } visible ? sessions.Where(session => visible.Contains(session.FacilityId)) : sessions;
}

/// <summary>
/// The answer to a read of one facility, or of a session, at a facility without Website in effect: 402 Payment Required
/// with problem code <see cref="Code"/> (owner decision 2026-12-01: not 404, which would read as "does not exist").
/// </summary>
public static class FacilityInactive
{
    public const string Code = "facility.subscription_inactive";

    public static ProblemHttpResult Problem() => TypedResults.Problem(
        statusCode: StatusCodes.Status402PaymentRequired,
        title: "Facility subscription inactive",
        detail: "This facility's timing data is not published: its Website subscription is not active.",
        extensions: new Dictionary<string, object?> { ["code"] = Code });
}

/// <summary>
/// The answer to a live read whose session is at a facility where a facility admin switched live timing off: 403 with
/// problem code <see cref="Code"/> and the facility's id. The session itself shows up in the rider's sessions as usual.
/// </summary>
public static class FacilityLiveTimingOff
{
    public const string Code = "facility.live_timing_off";

    public static ProblemHttpResult Problem(Guid facilityId) => TypedResults.Problem(
        statusCode: StatusCodes.Status403Forbidden,
        title: "Live timing switched off",
        detail: "This facility has switched live timing off. The session is still recorded and shows in the rider's sessions.",
        extensions: new Dictionary<string, object?> { ["code"] = Code, ["facilityId"] = facilityId });
}

/// <summary>
/// The optional <c>sport</c> filter of public all-facility lists (docs/multi-sport-plan.md "Default sport per host"):
/// keeps the visible facilities currently in the sport. A single-facility request ignores it, since the facility's own
/// sport wins.
/// </summary>
public static class SportFilter
{
    /// <summary>False for a name that is not a known sport; true with null when none was given.</summary>
    public static bool TryParse(string? text, out VeloTime.Module.Facilities.Interface.Sports.SportType? sport)
    {
        sport = null;
        if (text is null) return true;
        if (!Enum.TryParse<VeloTime.Module.Facilities.Interface.Sports.SportType>(text, ignoreCase: false, out var parsed)
            || !VeloTime.Module.Facilities.Interface.Sports.SportProfiles.IsKnown(parsed) || !char.IsUpper(text[0]))
            return false;
        sport = parsed;
        return true;
    }

    public static ProblemHttpResult UnknownSport() =>
        TypedResults.Problem(detail: "Select a known sport such as TrackCycling.", statusCode: 400);

    /// <exception cref="VeloTime.Module.Statistics.Service.FacilityLapsUnavailableException">Facilities could not answer.</exception>
    public static async Task<FacilityScope> NarrowAsync(this FacilityScope visible, VeloTime.Module.Statistics.Service.FacilitySports sports,
        VeloTime.Module.Facilities.Interface.Sports.SportType? sport, CancellationToken cancellationToken) =>
        sport is { } selected
            ? FacilityScope.Of(await sports.OfSportAsync(selected, visible.Visible, DateTime.UtcNow, cancellationToken))
            : visible;
}
