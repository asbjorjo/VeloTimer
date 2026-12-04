namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>A public Statistics profile's display name. Private profiles are never returned.</summary>
/// <param name="UserId">The profile owner's subject identifier.</param>
/// <param name="ProfileName">The public profile name.</param>
public sealed record PublicProfileNameDTO(Guid UserId, string ProfileName);

/// <summary>A bounded batch of user identifiers whose public profile names to resolve.</summary>
/// <param name="UserIds">The subject identifiers, at most 200 per request.</param>
public sealed record ResolvePublicProfileNamesRequest(IReadOnlyList<Guid> UserIds)
{
    public const int MaxUserIds = 200;
}
