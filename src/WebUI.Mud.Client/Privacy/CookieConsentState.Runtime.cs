using Microsoft.JSInterop;

namespace VeloTime.WebUI.Mud.Client.Privacy;

/// <summary>
/// The consent choice for one interactive session, shared by the banner and the Privacy page settings.
/// Seeded from prerender; a failed save leaves the previous choice in place and sets <see cref="Failed"/>.
/// </summary>
public sealed class CookieConsentState(IJSRuntime js) : IAsyncDisposable
{
    private IJSObjectReference? _module;

    public CookieConsentSnapshot? Snapshot { get; private set; }
    public bool Busy { get; private set; }
    public bool Failed { get; private set; }
    public event Action? Changed;

    public void Seed(CookieConsentSnapshot? snapshot)
    {
        if (Snapshot is null && snapshot is not null) Snapshot = snapshot;
    }

    public async Task ChooseAsync(bool allow)
    {
        if (Busy || Snapshot is not { Enabled: true }) return;
        Busy = true;
        Failed = false;
        Changed?.Invoke();
        try
        {
            _module ??= await js.InvokeAsync<IJSObjectReference>("import", CookieConsentRoutes.ModulePath);
            Snapshot = await _module.InvokeAsync<CookieConsentSnapshot>("choose", allow);
        }
        catch (Exception exception) when (exception is JSException or JSDisconnectedException or TaskCanceledException or InvalidOperationException)
        {
            Failed = true;
        }
        finally
        {
            Busy = false;
            Changed?.Invoke();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_module is not null) await _module.DisposeAsync();
        }
        catch (Exception exception) when (exception is JSException or JSDisconnectedException or TaskCanceledException) { }
    }
}
