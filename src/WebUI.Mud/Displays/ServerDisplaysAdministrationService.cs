using System.Text.Json;
using VeloTime.Module.Displays.Client;
using HttpValidationProblemDetails = VeloTime.Module.Displays.Client.HttpValidationProblemDetails;
using ProblemDetails = VeloTime.Module.Displays.Client.ProblemDetails;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Displays;

/// <summary>
/// Server rendering (prerender and interactive circuits) and the BFF: the Displays admin API with the user's token.
/// Generated-client failures become <see cref="DisplayUiException"/>, so both render modes report them alike.
/// </summary>
public sealed class ServerDisplaysAdministrationService(IDisplaysClient client) : IDisplaysAdministrationService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<DisplaySummaryDTO>> ListAsync(Guid? facilityId, CancellationToken ct) =>
        (await Call(() => client.ListDisplaysAsync(facilityId, ct))).ToList();

    public Task<DisplayAdministrationDTO> GetAsync(Guid id, CancellationToken ct) => Call(() => client.GetDisplayAsync(id, ct));

    public Task<DisplayAdministrationDTO> CreateAsync(DisplayDraftDTO draft, CancellationToken ct) =>
        Call(() => client.CreateDisplayAsync(draft, ct));

    public Task<DisplayAdministrationDTO> UpdateAsync(Guid id, UpdateDisplayRequest request, CancellationToken ct) =>
        Call(() => client.UpdateDisplayAsync(id, request, ct));

    public Task DeleteAsync(Guid id, CancellationToken ct) => Call(async () => { await client.DeleteDisplayAsync(id, ct); return true; });

    public Task<DisplayAdministrationDTO> DuplicateAsync(Guid id, DuplicateDisplayRequest request, CancellationToken ct) =>
        Call(() => client.DuplicateDisplayAsync(id, request, ct));

    public Task<DisplayContentDTO> PreviewAsync(DisplayDraftDTO draft, CancellationToken ct) =>
        Call(() => client.PreviewDisplayAsync(draft, ct));

    public async Task<IReadOnlyList<DisplayAssetDTO>> ListAssetsAsync(CancellationToken ct) =>
        (await Call(() => client.ListDisplayAssetsAsync(ct))).ToList();

    public Task<DisplayAssetUploadDTO> UploadAssetAsync(UploadDisplayAssetRequest request, CancellationToken ct) =>
        Call(() => client.UploadDisplayAssetAsync(request, ct));

    public Task<DisplayAssetDTO> RenameAssetAsync(Guid id, RenameDisplayAssetRequest request, CancellationToken ct) =>
        Call(() => client.RenameDisplayAssetAsync(id, request, ct));

    public Task DeleteAssetAsync(Guid id, CancellationToken ct) => Call(async () => { await client.DeleteDisplayAssetAsync(id, ct); return true; });

    public Task<FacilityScreenAccessDTO> GetFacilityAccessAsync(Guid facilityId, CancellationToken ct) =>
        Call(() => client.GetFacilityScreenAccessAsync(facilityId, ct));

    public Task<FacilityScreenAccessDTO> UpdateFacilityAccessAsync(Guid facilityId, UpdateFacilityScreenAccessRequest request, CancellationToken ct) =>
        Call(() => client.UpdateFacilityScreenAccessAsync(facilityId, request, ct));

    internal static async Task<T> Call<T>(Func<Task<T>> call)
    {
        try { return await call(); }
        catch (ApiException<HttpValidationProblemDetails> exception)
        {
            throw new DisplayUiException(exception.StatusCode, exception.Result.Code ?? DisplayErrorCodes.Invalid,
                exception.Result.Errors?.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()));
        }
        catch (ApiException<ProblemDetails> exception)
        {
            throw new DisplayUiException(exception.StatusCode, exception.Result.Code ?? Fallback(exception.StatusCode),
                references: References(exception.Result.AdditionalProperties));
        }
        catch (ApiException exception)
        {
            throw new DisplayUiException(exception.StatusCode is >= 400 and <= 599 ? exception.StatusCode : 503, Fallback(exception.StatusCode));
        }
        catch (HttpRequestException)
        {
            throw new DisplayUiException(503, DisplayErrorCodes.DependencyUnavailable);
        }
    }

    private static string Fallback(int status) => status switch
    {
        401 => DisplayUiCodes.AuthenticationRequired,
        403 => DisplayUiCodes.Forbidden,
        _ => DisplayUiCodes.RequestFailed
    };

    /// <summary>The <c>displays</c> extension of a 409 <c>displays.asset_in_use</c>.</summary>
    private static IReadOnlyList<DisplayReferenceDTO>? References(IDictionary<string, object>? extensions)
    {
        if (extensions is null || !extensions.TryGetValue("displays", out var value) || value is null) return null;
        try
        {
            var element = value is JsonElement json ? json : JsonSerializer.SerializeToElement(value, Json);
            return element.ValueKind == JsonValueKind.Array ? element.Deserialize<List<DisplayReferenceDTO>>(Json) : null;
        }
        catch (JsonException) { return null; }
    }
}
