using VeloTime.Module.Displays.Interface;

namespace VeloTime.Module.Displays.Service;

/// <summary>
/// The facilities whose displays the caller may manage (<c>displays.manage</c>, docs/access-control-plan.md phase 2).
/// Null <see cref="Facilities"/> means the platform (every facility). The API builds it from the caller's Access snapshot.
/// </summary>
public sealed record DisplayAccess(IReadOnlyList<Guid>? Facilities)
{
    public static DisplayAccess Platform { get; } = new((IReadOnlyList<Guid>?)null);

    public bool CanManage(Guid facilityId) => Facilities is null || Facilities.Contains(facilityId);

    /// <summary>Throws 403 <see cref="DisplayErrorCodes.Forbidden"/> unless the caller manages displays at the facility.</summary>
    public void Require(Guid facilityId)
    {
        if (!CanManage(facilityId)) throw Forbidden();
    }

    public static DisplayException Forbidden() => new(403, DisplayErrorCodes.Forbidden);
}
