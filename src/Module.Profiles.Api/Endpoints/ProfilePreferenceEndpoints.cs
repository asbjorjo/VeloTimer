using System.Security.Claims;
using Microsoft.Extensions.Caching.Hybrid;
using VeloTime.Module.Common;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using VeloTime.Module.Profiles.Interface;
using VeloTime.Module.Profiles.Interface.Data;
using VeloTime.Module.Profiles.Service;

namespace VeloTime.Module.Profiles.Api.Endpoints;

internal static class ProfilePreferenceEndpoints
{
    // Under the VeloTime prefix so production keeps these at Information while third-party categories log warnings only.
    private const string LogCategory = "VeloTime.Module.Profiles.Api.ProfilePreferences";
    private static readonly IReadOnlyList<TimeZoneOptionDTO> TimeZones = CreateTimeZoneCatalogue();
    private static readonly HashSet<string> TimeZoneIds = TimeZones.Select(zone => zone.Id).ToHashSet(StringComparer.Ordinal);

    internal static void MapProfilePreferenceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(ProfilePreferenceRoutes.CurrentLanguage, GetCurrentLanguagePreference)
            .RequireAuthorization()
            .WithName("GetCurrentLanguagePreference")
            .WithSummary("Get the authenticated user's language preference")
            .ProducesProblem(StatusCodes.Status403Forbidden);

        endpoints.MapPut(ProfilePreferenceRoutes.UpdateLanguage, UpdateLanguagePreference)
            .RequireAuthorization()
            .WithName("UpdateLanguagePreference")
            .WithSummary("Update the authenticated user's language preference")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        endpoints.MapGet(ProfilePreferenceRoutes.CurrentDisplayPreference, GetCurrentDisplayPreference)
            .RequireAuthorization()
            .WithName("GetCurrentDisplayPreference")
            .WithSummary("Get the authenticated user's display preferences")
            .ProducesProblem(StatusCodes.Status403Forbidden);

        endpoints.MapPut(ProfilePreferenceRoutes.UpdateDisplayPreference, UpdateDisplayPreference)
            .RequireAuthorization()
            .WithName("UpdateDisplayPreference")
            .WithSummary("Replace the authenticated user's display preferences")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        endpoints.MapPut(ProfilePreferenceRoutes.UpdateThemeMode, UpdateThemeMode)
            .RequireAuthorization()
            .WithName("UpdateThemePreference")
            .WithSummary("Set the authenticated user's theme mode without changing other display preferences")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        endpoints.MapGet(ProfilePreferenceRoutes.HomeFacility, GetHomeFacility)
            .RequireAuthorization()
            .WithName("GetHomeFacilityPreference")
            .WithSummary("Get the authenticated user's home facility; null when none is set")
            .ProducesProblem(StatusCodes.Status403Forbidden);

        endpoints.MapPut(ProfilePreferenceRoutes.HomeFacility, UpdateHomeFacility)
            .RequireAuthorization()
            .WithName("UpdateHomeFacilityPreference")
            .WithSummary("Set or clear (null) the authenticated user's home facility")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        endpoints.MapGet(ProfilePreferenceRoutes.AdminFacility, GetAdminFacility)
            .RequireAuthorization()
            .WithName("GetAdminFacilityPreference")
            .WithSummary("Get the facility the authenticated user's admin Overview opened last; null when none is saved")
            .ProducesProblem(StatusCodes.Status403Forbidden);

        endpoints.MapPut(ProfilePreferenceRoutes.AdminFacility, UpdateAdminFacility)
            .RequireAuthorization()
            .WithName("UpdateAdminFacilityPreference")
            .WithSummary("Save or clear (null) the facility the authenticated user's admin Overview opens")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        endpoints.MapGet(ProfilePreferenceRoutes.SupportedTimeZoneCatalogue, GetTimeZones)
            .RequireAuthorization()
            .WithName("GetSupportedTimeZones")
            .WithSummary("List supported IANA time zones");
    }

    private static async Task<Results<Ok<LanguagePreferenceDTO>, ProblemHttpResult>> GetCurrentLanguagePreference(
        ClaimsPrincipal user,
        ILanguagePreferenceService preferences,
        HybridCache cache,
        CancellationToken cancellationToken)
    {
        if (!TryGetIdentity(user, out var issuer, out var subject))
        {
            return InvalidIdentity();
        }

        var preference = await cache.GetOrCreateAsync(
            ProfilePreferenceCache.LanguagePreferenceKey(issuer, subject),
            async token => await preferences.GetAsync(issuer, subject, token),
            ProfilePreferenceCache.NewEntryOptions(),
            cancellationToken: cancellationToken);
        return TypedResults.Ok(preference);
    }

    private static async Task<Results<Ok<LanguagePreferenceDTO>, ProblemHttpResult>> UpdateLanguagePreference(
        ClaimsPrincipal user,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] UpdateLanguagePreferenceRequest? request,
        ILanguagePreferenceService preferences,
        HybridCache cache,
        ICacheInvalidationOperations invalidation,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        if (!TryGetIdentity(user, out var issuer, out var subject))
        {
            return InvalidIdentity();
        }

        if (!ProfileLanguageCodes.IsSupportedPreference(request?.Language))
        {
            return PreferenceProblem(
                "Invalid language preference",
                "Language must be exactly 'en' or 'nb-NO'.",
                ProfilePreferenceErrorCodes.InvalidLanguage);
        }

        var preference = await preferences.UpdateAsync(issuer, subject, request!.Language, cancellationToken);
        await ProfilePreferenceCache.InvalidateAsync(
            cache, invalidation, loggerFactory.CreateLogger(LogCategory), ProfilePreferenceCache.LanguagePreferenceKey(issuer, subject),
            nameof(UpdateLanguagePreference));
        return TypedResults.Ok(preference);
    }

    private static async Task<Results<Ok<DisplayPreferenceDTO>, ProblemHttpResult>> GetCurrentDisplayPreference(
        ClaimsPrincipal user,
        DisplayPreferenceService preferences,
        HybridCache cache,
        CancellationToken cancellationToken)
    {
        if (!TryGetIdentity(user, out var issuer, out var subject))
        {
            return InvalidIdentity<DisplayPreferenceDTO>();
        }

        var preference = await cache.GetOrCreateAsync(
            ProfilePreferenceCache.DisplayPreferenceKey(issuer, subject),
            async token => await preferences.GetAsync(issuer, subject, token),
            ProfilePreferenceCache.NewEntryOptions(),
            cancellationToken: cancellationToken);
        return TypedResults.Ok(preference);
    }

    private static async Task<Results<Ok<DisplayPreferenceDTO>, ProblemHttpResult>> UpdateDisplayPreference(
        ClaimsPrincipal user,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] UpdateDisplayPreferenceRequest? request,
        DisplayPreferenceService preferences,
        HybridCache cache,
        ICacheInvalidationOperations invalidation,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        if (!TryGetIdentity(user, out var issuer, out var subject))
        {
            return InvalidIdentity<DisplayPreferenceDTO>();
        }

        var problem = ValidateDisplayPreference(request);
        if (problem is not null)
        {
            return problem;
        }

        DisplayPreferenceDTO preference;
        try
        {
            preference = await preferences.SetAsync(issuer, subject, request!, cancellationToken);
        }
        catch (DisplayPreferenceValidationException exception)
        {
            return PreferenceProblem("Invalid display preference", exception.Message, exception.ErrorCode);
        }

        await ProfilePreferenceCache.InvalidateAsync(
            cache, invalidation, loggerFactory.CreateLogger(LogCategory), ProfilePreferenceCache.DisplayPreferenceKey(issuer, subject),
            nameof(UpdateDisplayPreference));
        return TypedResults.Ok(preference);
    }

    private static async Task<Results<Ok<DisplayPreferenceDTO>, ProblemHttpResult>> UpdateThemeMode(
        ClaimsPrincipal user,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] UpdateThemePreferenceRequest? request,
        DisplayPreferenceService preferences,
        HybridCache cache,
        ICacheInvalidationOperations invalidation,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        if (!TryGetIdentity(user, out var issuer, out var subject))
        {
            return InvalidIdentity<DisplayPreferenceDTO>();
        }

        if (!ProfileThemeModeCodes.IsSupportedMode(request?.ThemeMode))
        {
            return PreferenceProblem("Invalid theme mode", "Theme mode must be exactly 'system', 'light', or 'dark'.",
                ProfilePreferenceErrorCodes.InvalidThemeMode);
        }

        var preference = await preferences.SetThemeModeAsync(issuer, subject, request!.ThemeMode, cancellationToken);
        await ProfilePreferenceCache.InvalidateAsync(
            cache, invalidation, loggerFactory.CreateLogger(LogCategory), ProfilePreferenceCache.DisplayPreferenceKey(issuer, subject),
            nameof(UpdateThemeMode));
        return TypedResults.Ok(preference);
    }

    private static Ok<IReadOnlyList<TimeZoneOptionDTO>> GetTimeZones() => TypedResults.Ok(TimeZones);

    private static ProblemHttpResult? ValidateDisplayPreference(UpdateDisplayPreferenceRequest? request)
    {
        if (request is null || request.DistanceUnit is not (ProfileDisplayPreferenceCodes.Metres or ProfileDisplayPreferenceCodes.Feet))
        {
            return PreferenceProblem("Invalid distance unit", "Distance unit must be 'm' or 'ft'.", ProfilePreferenceErrorCodes.InvalidDistanceUnit);
        }

        if (request.SpeedUnit is not (ProfileDisplayPreferenceCodes.KilometresPerHour or ProfileDisplayPreferenceCodes.MilesPerHour or ProfileDisplayPreferenceCodes.MetresPerSecond))
        {
            return PreferenceProblem("Invalid speed unit", "Speed unit must be 'km/h', 'mph', or 'm/s'.", ProfilePreferenceErrorCodes.InvalidSpeedUnit);
        }

        if (request.TimeMode is not (ProfileDisplayPreferenceCodes.BrowserTime or ProfileDisplayPreferenceCodes.UtcTime or ProfileDisplayPreferenceCodes.NamedTimeZone))
        {
            return PreferenceProblem("Invalid time mode", "Time mode must be 'browser', 'utc', or 'timeZone'.", ProfilePreferenceErrorCodes.InvalidTimeMode);
        }

        if (request.TimeMode == ProfileDisplayPreferenceCodes.NamedTimeZone)
        {
            if (string.IsNullOrWhiteSpace(request.TimeZoneId))
            {
                return PreferenceProblem("Time zone required", "A time-zone ID is required for timeZone mode.", ProfilePreferenceErrorCodes.TimeZoneRequired);
            }
            if (!TimeZoneIds.Contains(request.TimeZoneId))
            {
                return PreferenceProblem("Invalid time zone", "Time-zone ID must be a supported IANA identifier.", ProfilePreferenceErrorCodes.InvalidTimeZone);
            }
        }
        else if (request.TimeZoneId is not null)
        {
            return PreferenceProblem("Time zone not allowed", "A time-zone ID is only allowed for timeZone mode.", ProfilePreferenceErrorCodes.TimeZoneNotAllowed);
        }

        if (!ProfileDateTimeCultureCodes.IsSupportedPreference(request.DateTimeCulture))
        {
            return PreferenceProblem("Invalid date/time culture", "Date/time culture must be null or exactly 'browser', 'en', or 'nb-NO'.", ProfilePreferenceErrorCodes.InvalidDateTimeCulture);
        }

        if (!ProfileHourCycleCodes.IsSupportedPreference(request.HourCycle))
        {
            return PreferenceProblem("Invalid hour cycle", "Hour cycle must be null or exactly 'h12' or 'h23'.", ProfilePreferenceErrorCodes.InvalidHourCycle);
        }

        if (!ProfileDateFormatCodes.IsSupportedPreference(request.DateFormat))
        {
            return PreferenceProblem("Invalid date format", "Date format must be null or exactly 'yyyy-MM-dd', 'dd.MM.yyyy', 'dd/MM/yyyy' or 'MM/dd/yyyy'.", ProfilePreferenceErrorCodes.InvalidDateFormat);
        }

        return null;
    }

    private static IReadOnlyList<TimeZoneOptionDTO> CreateTimeZoneCatalogue() => TimeZoneInfo.GetSystemTimeZones()
        .Select(zone =>
        {
            if (TimeZoneInfo.TryConvertIanaIdToWindowsId(zone.Id, out _))
            {
                return (Id: zone.Id, Zone: zone);
            }

            return TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var ianaId)
                ? (Id: ianaId, Zone: zone)
                : (Id: null, Zone: zone);
        })
        .Where(item => !string.IsNullOrWhiteSpace(item.Id))
        .GroupBy(item => item.Id!, StringComparer.Ordinal)
        .Select(group => group.OrderBy(item => item.Zone.Id, StringComparer.Ordinal).First())
        .Select(item => new TimeZoneOptionDTO(item.Id!, $"{item.Id} ({item.Zone.DisplayName})"))
        .OrderBy(zone => zone.Id, StringComparer.Ordinal)
        .ToArray();

    private static bool TryGetIdentity(ClaimsPrincipal user, out string issuer, out string subject)
    {
        issuer = user.FindFirstValue("iss") ?? string.Empty;
        subject = user.FindFirstValue("sub") ?? string.Empty;
        return !string.IsNullOrWhiteSpace(issuer) && !string.IsNullOrWhiteSpace(subject);
    }

    private static async Task<Results<Ok<HomeFacilityPreferenceDTO>, ProblemHttpResult>> GetHomeFacility(
        ClaimsPrincipal user, HomeFacilityPreferenceService preferences, CancellationToken cancellationToken)
    {
        if (!TryGetIdentity(user, out var issuer, out var subject))
            return InvalidIdentity();
        return TypedResults.Ok(await preferences.GetAsync(issuer, subject, cancellationToken));
    }

    private static async Task<Results<Ok<HomeFacilityPreferenceDTO>, ProblemHttpResult>> UpdateHomeFacility(
        ClaimsPrincipal user,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] UpdateHomeFacilityPreferenceRequest? request,
        HomeFacilityPreferenceService preferences,
        CancellationToken cancellationToken)
    {
        if (!TryGetIdentity(user, out var issuer, out var subject))
            return InvalidIdentity();
        if (request is null || request.FacilityId == Guid.Empty)
            return PreferenceProblem("Invalid home facility", "Home facility must be a non-empty facility ID, or null to clear it.",
                ProfilePreferenceErrorCodes.InvalidFacility);
        return TypedResults.Ok(await preferences.SetAsync(issuer, subject, request.FacilityId, cancellationToken));
    }

    private static async Task<Results<Ok<AdminFacilityPreferenceDTO>, ProblemHttpResult>> GetAdminFacility(
        ClaimsPrincipal user, AdminFacilityPreferenceService preferences, CancellationToken cancellationToken)
    {
        if (!TryGetIdentity(user, out var issuer, out var subject))
            return InvalidIdentity();
        return TypedResults.Ok(await preferences.GetAsync(issuer, subject, cancellationToken));
    }

    private static async Task<Results<Ok<AdminFacilityPreferenceDTO>, ProblemHttpResult>> UpdateAdminFacility(
        ClaimsPrincipal user,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] UpdateAdminFacilityPreferenceRequest? request,
        AdminFacilityPreferenceService preferences,
        CancellationToken cancellationToken)
    {
        if (!TryGetIdentity(user, out var issuer, out var subject))
            return InvalidIdentity();
        if (request is null || request.FacilityId == Guid.Empty)
            return PreferenceProblem("Invalid admin facility", "Admin facility must be a non-empty facility ID, or null to clear it.",
                ProfilePreferenceErrorCodes.InvalidFacility);
        return TypedResults.Ok(await preferences.SetAsync(issuer, subject, request.FacilityId, cancellationToken));
    }

    private static ProblemHttpResult InvalidIdentity() =>
        InvalidIdentity<object>();

    private static ProblemHttpResult InvalidIdentity<T>() => PreferenceProblem(
        "Invalid authenticated identity",
        "The validated identity must include non-blank issuer and subject claims.",
        ProfilePreferenceErrorCodes.InvalidIdentity,
        StatusCodes.Status403Forbidden);

    private static ProblemHttpResult PreferenceProblem(string title, string detail, string code, int statusCode = StatusCodes.Status400BadRequest) =>
        TypedResults.Problem(statusCode: statusCode, title: title, detail: detail, extensions: ErrorExtension(code));

    private static Dictionary<string, object?> ErrorExtension(string code) =>
        new() { ["code"] = code };
}
