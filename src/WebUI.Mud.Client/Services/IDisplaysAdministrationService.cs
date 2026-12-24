using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// Admin access to info screens (api/displays-contract.md). Server rendering calls the Displays API directly;
/// WebAssembly goes through the WebUI BFF routes under <c>/api/admin/displays</c>. Failures throw
/// <see cref="DisplayUiException"/>.
/// </summary>
public interface IDisplaysAdministrationService
{
    Task<IReadOnlyList<DisplaySummaryDTO>> ListAsync(Guid? facilityId, CancellationToken ct);
    Task<DisplayAdministrationDTO> GetAsync(Guid id, CancellationToken ct);
    Task<DisplayAdministrationDTO> CreateAsync(DisplayDraftDTO draft, CancellationToken ct);
    Task<DisplayAdministrationDTO> UpdateAsync(Guid id, UpdateDisplayRequest request, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<DisplayAdministrationDTO> DuplicateAsync(Guid id, DuplicateDisplayRequest request, CancellationToken ct);
    /// <summary>Composes the unsaved draft with live data; nothing is saved.</summary>
    Task<DisplayContentDTO> PreviewAsync(DisplayDraftDTO draft, CancellationToken ct);
    Task<IReadOnlyList<DisplayAssetDTO>> ListAssetsAsync(CancellationToken ct);
    Task<DisplayAssetUploadDTO> UploadAssetAsync(UploadDisplayAssetRequest request, CancellationToken ct);
    Task<DisplayAssetDTO> RenameAssetAsync(Guid id, RenameDisplayAssetRequest request, CancellationToken ct);
    /// <summary>A 409 <c>displays.asset_in_use</c> carries the referencing displays in <see cref="DisplayUiException.References"/>.</summary>
    Task DeleteAssetAsync(Guid id, CancellationToken ct);
    /// <summary>Who may open the facility's screens; version 0 when it was never saved.</summary>
    Task<FacilityScreenAccessDTO> GetFacilityAccessAsync(Guid facilityId, CancellationToken ct);
    Task<FacilityScreenAccessDTO> UpdateFacilityAccessAsync(Guid facilityId, UpdateFacilityScreenAccessRequest request, CancellationToken ct);
}

/// <summary>Codes the WebUI adds to the Displays API's <see cref="DisplayErrorCodes"/>.</summary>
public static class DisplayUiCodes
{
    public const string RequestFailed = "displays.request_failed";
    public const string AuthenticationRequired = "displays.authentication_required";
    public const string Forbidden = "displays.forbidden";
}

/// <summary>
/// A Displays request the server refused. <see cref="Errors"/> holds the camelCase field paths and
/// <see cref="DisplayRules"/> codes of a validation problem; <see cref="References"/> the displays that use an asset.
/// </summary>
public sealed class DisplayUiException(int status, string code, IReadOnlyDictionary<string, string[]>? errors = null,
    IReadOnlyList<DisplayReferenceDTO>? references = null) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors ?? new Dictionary<string, string[]>();
    public IReadOnlyList<DisplayReferenceDTO> References { get; } = references ?? [];

    public bool IsVersionConflict => Status == 409 && Code == DisplayErrorCodes.VersionConflict;
    public bool IsAssetInUse => Status == 409 && Code == DisplayErrorCodes.AssetInUse;

    /// <summary>A resource key for a general message about this failure.</summary>
    public string ResourceKey => Status switch
    {
        401 => "SignInRequired",
        403 => "NoPermission",
        404 => "DisplaysNotFound",
        409 when Code == DisplayErrorCodes.VersionConflict => "DisplaysVersionConflict",
        409 when Code == DisplayErrorCodes.AssetInUse => "DisplaysAssetInUse",
        400 => "DisplaysFixFields",
        503 when Code == DisplayErrorCodes.DependencyUnavailable => "DisplaysDependencyUnavailable",
        _ => "DisplaysRequestFailed"
    };
}
