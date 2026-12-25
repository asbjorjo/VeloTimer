namespace VeloTime.Module.Displays.Interface.Data;

/// <summary>
/// Who may open the info screens of one facility. Without networks and without a key the screens are open to everyone;
/// otherwise a viewer needs an address in <c>Networks</c> or the <c>Key</c> in the link. Version 0: never saved.
/// </summary>
/// <param name="Networks">Public addresses and CIDR ranges, normalised (<see cref="DisplayNetworks"/>).</param>
/// <param name="Key">The secret at the end of screen links; null when the secret link is off.</param>
public sealed record FacilityScreenAccessDTO(
    Guid FacilityId,
    long Version,
    IReadOnlyList<string> Networks,
    string? Key,
    DateTimeOffset? UpdatedAtUtc = null,
    string? UpdatedBy = null);

/// <summary>
/// Replaces the access rule. The server makes the key: <c>UseKey</c> keeps the current one or makes the first,
/// <c>NewKey</c> replaces it, so links with the old one stop working.
/// </summary>
public sealed record UpdateFacilityScreenAccessRequest(
    long ExpectedVersion,
    IReadOnlyList<string> Networks,
    bool UseKey,
    bool NewKey = false);

/// <summary>
/// The access rule of one enabled display, for the WebUI to check viewers against. Holds only a hash of the key,
/// because the route needs no sign-in.
/// </summary>
/// <param name="KeySha256">Lowercase hexadecimal SHA-256 of the key; null when the secret link is off.</param>
/// <param name="FacilityId">The display's facility, whose live stream the screen may follow. Null from a Displays release before it was sent.</param>
public sealed record DisplayAccessRuleDTO(IReadOnlyList<string> Networks, string? KeySha256, Guid? FacilityId = null);
