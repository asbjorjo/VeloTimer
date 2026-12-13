using VeloTime.Module.Access.Interface;
using VeloTime.Module.Notifications.Interface.Data;

namespace VeloTime.Module.Notifications.Interface;

/// <summary>
/// Authoring validation shared by the API and the admin editor. Keys are camelCase field paths matching the JSON
/// request; values are stable error codes the UI localizes.
/// </summary>
public static class NotificationRules
{
    public const string Required = "required";
    public const string TooLong = "too_long";
    public const string NotAllowed = "not_allowed";
    public const string EndBeforeStart = "end_before_start";
    public const string Invalid = "invalid";
    public const string NotFound = "not_found";

    public static IReadOnlyDictionary<string, string[]> Validate(NotificationContentDTO? content,
        NotificationSeverity severity, NotificationAudienceDTO? audience, DateTimeOffset startsAtUtc, DateTimeOffset? endsAtUtc,
        Guid? facilityId = null)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        Text(errors, "content.english", content?.English);
        Text(errors, "content.norwegianBokmal", content?.NorwegianBokmal);
        if (!Enum.IsDefined(severity)) errors["severity"] = [Invalid];
        if (facilityId == Guid.Empty) errors["facilityId"] = [Invalid];
        Audience(errors, audience);
        // A facility notice addressed to a role reaches holders of that role at the facility, so it must be a facility role.
        if (facilityId is not null && audience is { Kind: NotificationAudienceKind.Role } && !errors.ContainsKey("audience.role")
            && AccessRoles.Find(audience.Role)?.ObjectType != AccessObjectTypes.Facility)
            errors["audience.role"] = [NotAllowed];
        if (startsAtUtc == default) errors["startsAtUtc"] = [Required];
        if (endsAtUtc is { } end && startsAtUtc != default && end <= startsAtUtc) errors["endsAtUtc"] = [EndBeforeStart];
        return errors;
    }

    private static void Text(Dictionary<string, string[]> errors, string path, NotificationTextDTO? text)
    {
        Field(errors, path + ".title", text?.Title, NotificationLimits.MaximumTitleLength);
        Field(errors, path + ".body", text?.Body, NotificationLimits.MaximumBodyLength);
    }

    private static void Field(Dictionary<string, string[]> errors, string path, string? value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value)) errors[path] = [Required];
        else if (value.Length > maximum) errors[path] = [TooLong];
    }

    private static void Audience(Dictionary<string, string[]> errors, NotificationAudienceDTO? audience)
    {
        if (audience is null || !Enum.IsDefined(audience.Kind))
        {
            errors["audience.kind"] = [Invalid];
            return;
        }
        var role = audience.Kind == NotificationAudienceKind.Role;
        var user = audience.Kind == NotificationAudienceKind.User;
        if (role && string.IsNullOrWhiteSpace(audience.Role)) errors["audience.role"] = [Required];
        else if (role && AccessRoles.Find(audience.Role) is null) errors["audience.role"] = [Invalid];
        if (!role && audience.Role is not null) errors["audience.role"] = [NotAllowed];
        if (user && string.IsNullOrWhiteSpace(audience.RecipientIssuer)) errors["audience.recipientIssuer"] = [Required];
        if (!user && audience.RecipientIssuer is not null) errors["audience.recipientIssuer"] = [NotAllowed];
        if (user && string.IsNullOrWhiteSpace(audience.RecipientSubject)) errors["audience.recipientSubject"] = [Required];
        if (!user && audience.RecipientSubject is not null) errors["audience.recipientSubject"] = [NotAllowed];
    }
}
