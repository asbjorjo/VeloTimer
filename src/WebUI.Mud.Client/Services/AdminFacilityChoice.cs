namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The facility the admin pages work on, shared by the Overview and every facility page (docs/facility-admin-overview-plan.md
/// "Shared facility choice"). The page's own picker reads it as its default and writes it back when the admin switches.
/// The choice is kept for the circuit and saved on the account; it starts from the saved choice, then the home facility.
/// </summary>
public sealed class AdminFacilityChoice(IAdminFacilityService saved, IHomeFacilityService home)
{
    private Guid? _current;
    private bool _loaded;

    /// <summary>
    /// The facility to open among <paramref name="listed"/>: the requested one (a URL), else the current choice, else the saved
    /// choice, else the home facility; null when none of those is listed. Reading the account is best effort.
    /// </summary>
    public async Task<Guid?> PickAsync(IEnumerable<Guid> listed, Guid? requested = null, CancellationToken cancellationToken = default)
    {
        var set = listed as IReadOnlyCollection<Guid> ?? listed.ToList();
        bool Listed(Guid? id) => id is { } value && set.Contains(value);
        if (Listed(requested)) return requested;
        if (!_loaded)
        {
            try { _current ??= await saved.GetAsync(cancellationToken); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested) { }
            _loaded = true;
        }
        if (Listed(_current)) return _current;
        try { if (await home.GetAsync(cancellationToken) is { } homeId && Listed(homeId)) return homeId; }
        catch (Exception) when (!cancellationToken.IsCancellationRequested) { }
        return null;
    }

    /// <summary>Makes <paramref name="facilityId"/> the shared choice and saves it on the account (best effort).</summary>
    public async Task RememberAsync(Guid facilityId, CancellationToken cancellationToken = default)
    {
        var changed = _current != facilityId;
        _current = facilityId;
        _loaded = true;
        if (!changed) return;
        try { await saved.SaveAsync(facilityId, cancellationToken); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested) { }
    }
}
