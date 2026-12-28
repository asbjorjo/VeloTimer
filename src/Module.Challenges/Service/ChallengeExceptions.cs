using VeloTime.Module.Challenges.Interface;

namespace VeloTime.Module.Challenges.Service;

/// <summary>A failure the API maps to a problem response with a stable <c>code</c>.</summary>
public sealed class ChallengeException(int statusCode, string code) : Exception(code)
{
    public int StatusCode { get; } = statusCode;
    public string Code { get; } = code;
}

/// <summary>Field-level validation failures: camelCase paths to <see cref="ChallengeFieldCodes"/>.</summary>
public sealed class ChallengeValidationException(IReadOnlyDictionary<string, string[]> errors) : Exception("Challenge validation failed.")
{
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;
}

/// <summary>
/// The facilities whose challenges the caller runs (<c>challenges.manage</c>); null is the platform. A challenge needs
/// every facility it counts, and one at all facilities needs the platform.
/// </summary>
public sealed record ChallengeAccess(IReadOnlyList<Guid>? Facilities)
{
    public bool IsPlatform => Facilities is null;

    public void Require(bool allFacilities, IEnumerable<Guid> facilityIds)
    {
        if (Facilities is not { } granted) return;
        if (allFacilities || !facilityIds.All(granted.Contains)) throw Forbidden();
    }

    public void RequirePlatform()
    {
        if (!IsPlatform) throw Forbidden();
    }

    private static ChallengeException Forbidden() => new(403, ChallengeErrorCodes.Forbidden);
}

