namespace VeloTime.WebUI.Mud.Client.ViewModel;

public class FacilityView
{
    public Guid Id { get; init; }
    public string Name { get; set; } = string.Empty;
    /// <summary>IANA time zone id; the facility's local day starts at midnight here.</summary>
    public string TimeZone { get; set; } = string.Empty;
    public IEnumerable<InstallationView> Installations { get; set; } = Array.Empty<InstallationView>();
    public IEnumerable<Guid> LayoutId { get; set; } = Array.Empty<Guid>();
    public bool IsSelected { get; set; } = false;
    /// <summary>
    /// Website is not in effect here (facility subscriptions). Only platform admins get such facilities from the
    /// visible list; pickers label them "Disabled".
    /// </summary>
    public bool WebsiteOff { get; set; }

    /// <summary>The facility's current sport; the participant words of its pages follow it.</summary>
    public VeloTime.Module.Facilities.Interface.Sports.SportType Sport { get; set; } =
        VeloTime.Module.Facilities.Interface.Sports.SportProfiles.DefaultSport;

    /// <summary>The picker text: the name, with the "Disabled" marker while Website is off.</summary>
    public string PickerName(Microsoft.Extensions.Localization.IStringLocalizer localizer) =>
        WebsiteOff ? $"{Name} · {localizer["FacilityDisabledMarker"]}" : Name;
}
