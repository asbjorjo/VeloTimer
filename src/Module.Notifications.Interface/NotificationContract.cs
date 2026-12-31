using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VeloTime.Module.Notifications.Interface;

/// <summary>Stable string-only enum encoding, independent of host serializer options.</summary>
public sealed class NotificationEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    private static readonly Dictionary<T, string> Names = Enum.GetValues<T>().ToDictionary(value => value,
        value => typeof(T).GetField(value.ToString())!.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()!.Name);

    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            foreach (var pair in Names)
                if (pair.Value == reader.GetString()) return pair.Key;
        throw new JsonException($"Invalid {typeof(T).Name} code.");
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
    {
        if (!Names.TryGetValue(value, out var name)) throw new JsonException($"Invalid {typeof(T).Name} value.");
        writer.WriteStringValue(name);
    }
}

[JsonConverter(typeof(NotificationEnumConverter<NotificationSeverity>))]
public enum NotificationSeverity
{
    [JsonStringEnumMemberName("info")] Info = 1,
    [JsonStringEnumMemberName("warning")] Warning = 2,
    [JsonStringEnumMemberName("error")] Error = 3
}

[JsonConverter(typeof(NotificationEnumConverter<NotificationAudienceKind>))]
public enum NotificationAudienceKind
{
    [JsonStringEnumMemberName("everyone")] Everyone = 1,
    [JsonStringEnumMemberName("authenticated")] Authenticated = 2,
    [JsonStringEnumMemberName("role")] Role = 3,
    [JsonStringEnumMemberName("user")] User = 4
}

/// <summary>How long a reader hides a notice. Which options a notice offers follows its severity.</summary>
[JsonConverter(typeof(NotificationEnumConverter<NotificationHideOption>))]
public enum NotificationHideOption
{
    /// <summary>Until the notice ends. Stored on the server for signed-in readers.</summary>
    [JsonStringEnumMemberName("good")] Good = 1,
    /// <summary>For <see cref="NotificationLimits.HideForDaySeconds"/>. Stored on the server.</summary>
    [JsonStringEnumMemberName("day")] Day = 2,
    /// <summary>For the current browser session. Kept by the WebUI in a session cookie, never by the API.</summary>
    [JsonStringEnumMemberName("session")] Session = 3
}

public static class NotificationHideOptions
{
    /// <summary>The hide options a reader is offered for a severity; the first is the default (the X button).</summary>
    public static IReadOnlyList<NotificationHideOption> For(NotificationSeverity severity) => severity switch
    {
        NotificationSeverity.Info => [NotificationHideOption.Good],
        NotificationSeverity.Warning => [NotificationHideOption.Good, NotificationHideOption.Day],
        NotificationSeverity.Error => [NotificationHideOption.Session],
        _ => []
    };

    /// <summary>True when the API stores this option (session hides live in a WebUI cookie).</summary>
    public static bool IsStoredByApi(NotificationHideOption option) =>
        option is NotificationHideOption.Good or NotificationHideOption.Day;
}

public static class NotificationRoutes
{
    public const string Active = "/api/notifications/active";
    public const string Hide = "/api/notifications/{id:guid}/hide";
    public const string Administration = "/api/admin/notifications";
    public const string AdministrationItem = "/api/admin/notifications/{id:guid}";
    public const string End = "/api/admin/notifications/{id:guid}/end";
    /// <summary>Service clients send a notice to one user (idempotent on the id the caller chooses).</summary>
    public const string SendToUser = "/api/system/notifications/{id:guid}";
    /// <summary>Open facility notices, for the Facilities deletion check.</summary>
    public const string FacilityDependencies = "/api/notifications/references/facilities/{id:guid}/dependencies";
    /// <summary>Query parameter of <see cref="Active"/>, repeatable: facilities whose notices to include with the global ones.</summary>
    public const string FacilityQuery = "facilityId";
}

/// <summary>
/// The shared Access policy for notification administration: notifications.manage anywhere. Platform holders manage
/// every notice; facility holders (facility admins) manage their facilities' notices only.
/// </summary>
public static class NotificationAuthorization
{
    public const string AdministrationPolicy = "Notifications.Admin";
    /// <summary>notifications.send on the platform: service clients sending a notice to one user.</summary>
    public const string SendPolicy = "Notifications.Send";
}

public static class NotificationLimits
{
    public const int MaximumTitleLength = 200;
    public const int MaximumBodyLength = 4_000;
    /// <summary>The active list also carries notices starting within this many seconds (SI), so clients can show them on time.</summary>
    public const int LookaheadSeconds = 86_400;
    /// <summary>Upper bound on the unpaged active list; more is logged as a warning and truncated.</summary>
    public const int MaximumActive = 50;
    public const int HideForDaySeconds = 86_400;
    /// <summary>At most this many facilities per active-list read; extra ids are ignored.</summary>
    public const int MaximumFacilities = 10;
}

/// <summary>ProblemDetails extension "code" values.</summary>
public static class NotificationErrorCodes
{
    public const string Invalid = "notifications.invalid";
    public const string AuthenticationRequired = "notifications.authentication_required";
    public const string Forbidden = "notifications.forbidden";
    public const string RequestFailed = "notifications.request_failed";
    public const string TooManyBugReports = "notifications.too_many_bug_reports";
    public const string DependencyUnavailable = "notifications.dependency_unavailable";
    public const string NotFound = "notifications.not_found";
    public const string VersionConflict = "notifications.version_conflict";
    public const string HideOptionNotAllowed = "notifications.hide_option_not_allowed";
}
