namespace VeloTime.Module.Facilities.Model;

/// <summary>
/// One paid feature at one facility (docs/facility-subscription-plan.md). A missing row means off. Platform admins set
/// it by hand today (<see cref="Source"/> "manual"); Stripe facility plans will write the same rows later.
/// </summary>
public class FacilitySubscription
{
    public const int NoteMaxLength = 500;
    public const string ManualSource = "manual";

    public Guid FacilityId { get; init; }
    public string Feature { get; init; } = "";
    public bool Active { get; set; }
    public string Source { get; set; } = ManualSource;
    public DateTimeOffset? ValidUntilUtc { get; set; }
    public string? Note { get; set; }
    public string ChangedBy { get; set; } = "";
    public DateTimeOffset ChangedAtUtc { get; set; }
    public int Version { get; set; }

    public bool IsActiveAt(DateTimeOffset nowUtc) => Active && (ValidUntilUtc is not { } until || nowUtc < until);
}

/// <summary>Append-only history of subscription changes, for the admin page.</summary>
public class FacilitySubscriptionChange
{
    public Guid Id { get; init; }
    public Guid FacilityId { get; init; }
    public string Feature { get; init; } = "";
    public bool Active { get; init; }
    public DateTimeOffset? ValidUntilUtc { get; init; }
    public string? Note { get; init; }
    public string ChangedBy { get; init; } = "";
    public DateTimeOffset ChangedAtUtc { get; init; }
}
