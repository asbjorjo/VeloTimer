using Microsoft.JSInterop;

namespace VeloTime.WebUI.Mud.Client.Theme;

/// <summary>
/// Light/dark mode for one interactive session. The mode ("system", "light" or "dark") and the
/// resolved dark flag are kept in cookies by wwwroot/theme.js, so the server renders the right
/// palette before interactivity starts. For a signed-in user the account's saved mode wins once
/// display preferences load (<see cref="ApplySavedAsync"/>), and a choice made here is reported
/// through <see cref="Chosen"/> so the layout can save it to the account.
/// </summary>
public sealed class ThemeState(IJSRuntime js) : IDisposable
{
    public const string System = "system";
    public const string Light = "light";
    public const string Dark = "dark";

    private DotNetObjectReference<ThemeState>? _reference;
    private bool _seeded;

    public string Mode { get; private set; } = System;
    public bool IsDark { get; private set; }
    public bool Loaded { get; private set; }
    public event Action? Changed;
    /// <summary>Raised after the user picks a mode in this session (not for <see cref="ApplySavedAsync"/>).</summary>
    public event Func<string, Task>? Chosen;
    private bool _chosen;

    /// <summary>Uses the server's view of the resolved dark cookie until the browser has been asked.</summary>
    public void Seed(bool dark)
    {
        if (_seeded || Loaded) return;
        _seeded = true;
        IsDark = dark;
    }

    public async Task LoadAsync()
    {
        if (Loaded) return;
        var state = await js.InvokeAsync<ThemeSnapshot>("velotimeTheme.state");
        Mode = Normalize(state.Mode);
        Loaded = true;
        _reference ??= DotNetObjectReference.Create(this);
        await js.InvokeVoidAsync("velotimeTheme.watch", _reference);
        Apply(state.Dark);
    }

    /// <summary>The user's choice: rewrites the cookies, then reports it through <see cref="Chosen"/>.</summary>
    public async Task SetAsync(string mode)
    {
        mode = Normalize(mode);
        _chosen = true;
        await WriteAsync(mode);
        if (Chosen is { } chosen) await chosen(mode);
    }

    /// <summary>
    /// Applies the mode saved on the account and rewrites the cookies so the next first paint uses it.
    /// Null (never saved) keeps the browser's choice. A choice already made in this session wins.
    /// </summary>
    public async Task ApplySavedAsync(string? mode)
    {
        if (mode is not (System or Light or Dark) || _chosen || !Loaded || mode == Mode) return;
        await WriteAsync(mode);
    }

    private async Task WriteAsync(string mode)
    {
        var dark = await js.InvokeAsync<bool>("velotimeTheme.set", mode);
        Mode = mode;
        Apply(dark);
    }

    [JSInvokable]
    public void SystemChanged(bool dark)
    {
        if (Mode == System) Apply(dark);
    }

    private void Apply(bool dark)
    {
        IsDark = dark;
        Changed?.Invoke();
    }

    private static string Normalize(string? mode) => mode is Light or Dark ? mode : System;

    public void Dispose() => _reference?.Dispose();

    private sealed record ThemeSnapshot(string Mode, bool Dark);
}
