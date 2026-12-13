using Microsoft.Extensions.Localization;
using VeloTime.Module.Facilities.Interface.Sports;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The participant words of a sport (docs/multi-sport-plan.md "Labels"): rider, skater, runner or athlete, in the
/// SportParticipant_* and SportParticipants_* resources. Sport names come from Facilities' <see cref="SportType"/>;
/// unknown or missing names read as <see cref="SportProfiles.DefaultSport"/>.
/// </summary>
public static class SportWords
{
    public static SportType Parse(string? sport) =>
        Enum.TryParse<SportType>(sport, out var parsed) && SportProfiles.IsKnown(parsed) ? parsed : SportProfiles.DefaultSport;

    /// <summary>Resource key of the capitalised singular noun ("Rider").</summary>
    public static string ParticipantKey(SportType sport) => $"SportParticipant_{sport}";

    /// <summary>Resource key of the capitalised plural noun ("Riders").</summary>
    public static string ParticipantsKey(SportType sport) => $"SportParticipants_{sport}";

    public static string Participant(IStringLocalizer localizer, SportType sport) => localizer[ParticipantKey(sport)].Value;

    public static string Participants(IStringLocalizer localizer, SportType sport) => localizer[ParticipantsKey(sport)].Value;
}
