using Generated = global::VeloTime.Module.Facilities.Client;
using Facilities = VeloTime.Module.Facilities.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>Maps the generated Facilities client's subscription types to the shared contracts.</summary>
internal static class FacilitySubscriptionMapping
{
    public static Facilities.FacilityVisibilitySnapshot ToContract(Generated.FacilityVisibilitySnapshot? snapshot) => new()
    {
        Facilities = (snapshot?.Facilities ?? []).Where(entry => entry is not null).Select(entry => new Facilities.FacilityVisibilityEntry
        {
            FacilityId = entry.FacilityId, Website = entry.Website, Displays = entry.Displays,
            WebsiteUntilUtc = entry.WebsiteUntilUtc, DisplaysUntilUtc = entry.DisplaysUntilUtc, LiveTimingOff = entry.LiveTimingOff,
            OfficialFromUtc = entry.OfficialFromUtc, TimeZone = entry.TimeZone,
        }).ToList(),
    };

    public static Facilities.FacilitySubscriptionDTO ToContract(Generated.FacilitySubscriptionDTO? subscription, Guid facilityId)
    {
        if (subscription is null || subscription.FacilityId != facilityId || subscription.Features is null)
            throw new InvalidDataException("The facility subscription response is invalid.");
        return new Facilities.FacilitySubscriptionDTO
        {
            FacilityId = subscription.FacilityId,
            Features = subscription.Features.Where(feature => feature is not null).Select(feature => new Facilities.FacilitySubscriptionFeatureDTO
            {
                Feature = feature.Feature ?? "", Active = feature.Active, InEffect = feature.InEffect, ValidUntilUtc = feature.ValidUntilUtc,
                Note = feature.Note, ChangedBy = feature.ChangedBy, ChangedAtUtc = feature.ChangedAtUtc, Version = feature.Version,
            }).ToList(),
            History = (subscription.History ?? []).Where(change => change is not null).Select(change => new Facilities.FacilitySubscriptionChangeDTO
            {
                Feature = change.Feature ?? "", Active = change.Active, ValidUntilUtc = change.ValidUntilUtc, Note = change.Note,
                ChangedBy = change.ChangedBy ?? "", ChangedAtUtc = change.ChangedAtUtc,
            }).ToList(),
        };
    }
}
