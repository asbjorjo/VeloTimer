using VeloTime.Module.Challenges.Client;
using VeloTime.Module.Challenges.Interface;
using VeloTime.WebUI.Mud.Client.Services;
using HttpValidationProblemDetails = VeloTime.Module.Challenges.Client.HttpValidationProblemDetails;
using ProblemDetails = VeloTime.Module.Challenges.Client.ProblemDetails;

namespace VeloTime.WebUI.Mud.Challenges;

/// <summary>
/// Server rendering (prerender and interactive circuits) and the BFF: the Challenges admin API with the user's token.
/// Generated-client failures become <see cref="ChallengeUiException"/>, so both render modes report them alike.
/// </summary>
public sealed class ServerChallengesAdministrationService(IChallengesClient client) : IChallengesAdministrationService
{
    public async Task<IReadOnlyList<ChallengeSummaryDTO>> ListAsync(CancellationToken ct) =>
        (await Call(() => client.ListChallengesAsync(null, ct))).ToList();

    public Task<ChallengeAdministrationDTO> GetAsync(Guid id, CancellationToken ct) => Call(() => client.GetChallengeAsync(id, ct));

    public Task<ChallengeAdministrationDTO> CreateAsync(ChallengeDraftDTO draft, CancellationToken ct) => Call(() => client.CreateChallengeAsync(draft, ct));

    public Task<ChallengeAdministrationDTO> UpdateAsync(Guid id, UpdateChallengeRequest request, CancellationToken ct) =>
        Call(() => client.UpdateChallengeAsync(id, request, ct));

    public Task DeleteAsync(Guid id, CancellationToken ct) => Call(async () => { await client.DeleteChallengeAsync(id, ct); return true; });

    public Task<ChallengeAdministrationDTO> CopyAsync(Guid id, CancellationToken ct) => Call(() => client.CopyChallengeAsync(id, ct));

    public Task<ChallengeAdministrationDTO> ActAsync(Guid id, ChallengeAdminAction action, ChallengeActionRequest request, CancellationToken ct) =>
        Call(() => action switch
        {
            ChallengeAdminAction.Publish => client.PublishChallengeAsync(id, request, ct),
            ChallengeAdminAction.Cancel => client.CancelChallengeAsync(id, request, ct),
            ChallengeAdminAction.Hold => client.HoldChallengeAsync(id, request, ct),
            ChallengeAdminAction.Release => client.ReleaseChallengeAsync(id, request, ct),
            ChallengeAdminAction.Finish => client.FinishChallengeAsync(id, request, ct),
            ChallengeAdminAction.Archive => client.ArchiveChallengeAsync(id, request, ct),
            ChallengeAdminAction.Restore => client.RestoreChallengeAsync(id, request, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        });

    public Task<ChallengeStandingsDTO> GetStandingsAsync(Guid id, CancellationToken ct) => Call(() => client.GetChallengeStandingsAsync(id, ct));

    public async Task<IReadOnlyList<ChallengeTrophyDTO>> ListTrophiesAsync(Guid id, CancellationToken ct) =>
        (await Call(() => client.ListChallengeTrophiesAsync(id, ct))).ToList();

    public Task WithdrawTrophyAsync(Guid id, Guid trophyId, WithdrawTrophyRequest request, CancellationToken ct) =>
        Call(async () => { await client.WithdrawChallengeTrophyAsync(id, trophyId, request, ct); return true; });

    public async Task<IReadOnlyList<ChallengeHistoryEntryDTO>> GetHistoryAsync(Guid id, CancellationToken ct) =>
        (await Call(() => client.GetChallengeHistoryAsync(id, ct))).ToList();

    internal static async Task<T> Call<T>(Func<Task<T>> call)
    {
        try { return await call(); }
        catch (ApiException<HttpValidationProblemDetails> exception)
        {
            throw new ChallengeUiException(exception.StatusCode, exception.Result.Code ?? ChallengeErrorCodes.Invalid,
                exception.Result.Errors?.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()));
        }
        catch (ApiException<ProblemDetails> exception)
        {
            throw new ChallengeUiException(exception.StatusCode, exception.Result.Code ?? ChallengeUiCodes.ForStatus(exception.StatusCode));
        }
        catch (ApiException exception)
        {
            throw new ChallengeUiException(exception.StatusCode is >= 400 and <= 599 ? exception.StatusCode : 503, ChallengeUiCodes.ForStatus(exception.StatusCode));
        }
        catch (HttpRequestException)
        {
            throw new ChallengeUiException(503, ChallengeErrorCodes.DependencyUnavailable);
        }
    }
}
