using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>A notice as the admin editor holds it. Times are wall clock in the display zone until saved.</summary>
public sealed class NotificationDraft
{
    public string EnglishTitle { get; set; } = "";
    public string EnglishBody { get; set; } = "";
    public string NorwegianTitle { get; set; } = "";
    public string NorwegianBody { get; set; } = "";
    public NotificationSeverity Severity { get; set; } = NotificationSeverity.Info;
    public NotificationAudienceKind Audience { get; set; } = NotificationAudienceKind.Everyone;
    public string Role { get; set; } = "";
    public string Issuer { get; set; } = "";
    public string Subject { get; set; } = "";
    public ZonedInstantDraft Start { get; set; } = new();
    public bool HasEnd { get; set; }
    public ZonedInstantDraft End { get; set; } = new();
    /// <summary>The facility the notice is about; null for a global notice.</summary>
    public Guid? FacilityId { get; set; }

    public static NotificationDraft New(DateTimeOffset now, EffectiveDisplaySettings display, Guid? facilityId = null) => new()
    {
        FacilityId = facilityId,
        Start = ZonedInstantDraft.FromInstant(now, display),
        End = ZonedInstantDraft.FromInstant(now.AddDays(1), display)
    };

    public static NotificationDraft From(NotificationAdministrationDTO notice, EffectiveDisplaySettings display) => new()
    {
        EnglishTitle = notice.Content.English.Title,
        EnglishBody = notice.Content.English.Body,
        NorwegianTitle = notice.Content.NorwegianBokmal.Title,
        NorwegianBody = notice.Content.NorwegianBokmal.Body,
        Severity = notice.Severity,
        FacilityId = notice.FacilityId,
        Audience = notice.Audience.Kind,
        Role = notice.Audience.Role ?? "",
        Issuer = notice.Audience.RecipientIssuer ?? "",
        Subject = notice.Audience.RecipientSubject ?? "",
        Start = ZonedInstantDraft.FromInstant(notice.StartsAtUtc, display),
        HasEnd = notice.EndsAtUtc.HasValue,
        End = ZonedInstantDraft.FromInstant(notice.EndsAtUtc ?? notice.StartsAtUtc.AddDays(1), display)
    };

    public NotificationContentDTO Content => new(new(EnglishTitle, EnglishBody), new(NorwegianTitle, NorwegianBody));

    /// <summary>Recipient fields are sent exactly as typed; only the fields of the chosen audience are sent.</summary>
    public NotificationAudienceDTO AudienceValue => new(Audience,
        Audience == NotificationAudienceKind.Role ? Role : null,
        Audience == NotificationAudienceKind.User ? Issuer : null,
        Audience == NotificationAudienceKind.User ? Subject : null);

    /// <summary>Compares drafts for unsaved changes.</summary>
    public string Signature => string.Join('\u001f', EnglishTitle, EnglishBody, NorwegianTitle, NorwegianBody, Severity, Audience,
        Role, Issuer, Subject, FacilityId, Start.Wall, Start.Offset, HasEnd, HasEnd ? End.Wall : null, HasEnd ? End.Offset : null);

    /// <summary>
    /// The values to save, or the same field errors the API would return (keys like <c>content.english.title</c>).
    /// A wall time that does not exist or is ambiguous in the zone is an <c>invalid</c> start or end.
    /// </summary>
    public NotificationDraftResult Build(EffectiveDisplaySettings display)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var start = Resolve(Start, display, "startsAtUtc", errors);
        var end = HasEnd ? Resolve(End, display, "endsAtUtc", errors) : null;
        foreach (var (key, value) in NotificationRules.Validate(Content, Severity, AudienceValue, start ?? default, end, FacilityId))
            if (!(key == "startsAtUtc" && errors.ContainsKey(key))) errors.TryAdd(key, value);
        return errors.Count > 0 || start is null ? new(null, errors) :
            new(new(Content, Severity, AudienceValue, start.Value, end, FacilityId), errors);
    }

    private static DateTimeOffset? Resolve(ZonedInstantDraft draft, EffectiveDisplaySettings display, string key, Dictionary<string, string[]> errors)
    {
        try { return draft.Resolve(display); }
        catch (PresentationValidationException exception)
        {
            errors[key] = [exception.ResourceKey == "RequiredError" ? NotificationRules.Required : NotificationRules.Invalid];
            return null;
        }
    }
}

public sealed record NotificationDraftResult(CreateNotificationRequest? Request, IReadOnlyDictionary<string, string[]> Errors);
