using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>The server transport: the Statistics API's <c>/me/ranking-profile</c> and <c>/me/profile-visibility</c> with the signed-in user's token.</summary>
public sealed class RankingProfileService(IStatisticsClient statistics) : IRankingProfileService
{
    public Task<Contracts.RankingProfileDTO> GetAsync(CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var profile = await statistics.GetOwnRankingProfileAsync(cancellationToken);
            return new Contracts.RankingProfileDTO(ToDate(profile.BirthDate), profile.Gender, profile.ShowBirthday);
        });

    public Task<Contracts.RankingProfileDTO> SaveAsync(Contracts.RankingProfileDTO profile, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var saved = await statistics.SaveOwnRankingProfileAsync(
                new RankingProfileDTO { BirthDate = ToOffset(profile.BirthDate), Gender = profile.Gender, ShowBirthday = profile.ShowBirthday }, cancellationToken);
            return new Contracts.RankingProfileDTO(ToDate(saved.BirthDate), saved.Gender, saved.ShowBirthday);
        });

    public Task<Contracts.ProfileVisibilityDTO> GetVisibilityAsync(CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
            new Contracts.ProfileVisibilityDTO((await statistics.GetOwnProfileVisibilityAsync(cancellationToken)).IsPublic));

    public Task<Contracts.ProfileVisibilityDTO> SaveVisibilityAsync(Contracts.ProfileVisibilityDTO visibility, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
            new Contracts.ProfileVisibilityDTO((await statistics.SaveOwnProfileVisibilityAsync(
                new ProfileVisibilityDTO { IsPublic = visibility.IsPublic }, cancellationToken)).IsPublic));

    public Task<Contracts.ProfileNameDTO> GetNameAsync(CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var name = await statistics.GetOwnProfileNameAsync(cancellationToken);
            return new Contracts.ProfileNameDTO(name.Name, name.IsDefault);
        });

    public Task<Contracts.ProfileNameDTO> SaveNameAsync(Contracts.ProfileNameDTO name, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var saved = await statistics.SaveOwnProfileNameAsync(new ProfileNameDTO { Name = name.Name }, cancellationToken);
            return new Contracts.ProfileNameDTO(saved.Name, saved.IsDefault);
        });

    // The generated client carries an OpenAPI "date" as a DateTimeOffset written as yyyy-MM-dd; only the date counts.
    private static DateOnly? ToDate(DateTimeOffset? value) => value is { } date ? DateOnly.FromDateTime(date.DateTime) : null;

    private static DateTimeOffset? ToOffset(DateOnly? value) =>
        value is { } date ? new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;
}
