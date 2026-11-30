using System.Text.Json;
using Microsoft.JSInterop;
using VeloTime.Module.Profiles.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.Theme;

namespace VeloTime.Platform.Test;

/// <summary>Issue #182: the signed-in theme choice is saved to the account and wins over the cookie.</summary>
public sealed class ThemePreferenceTests
{
    [Fact]
    public async Task SavedMode_RewritesCookie_NullKeepsBrowserChoice()
    {
        var browser = new ThemeBrowser("light");
        var theme = new ThemeState(browser);
        await theme.LoadAsync();

        await theme.ApplySavedAsync(null);
        Assert.Equal("light", theme.Mode);
        Assert.Empty(browser.Writes);

        await theme.ApplySavedAsync("dark");
        Assert.Equal("dark", theme.Mode);
        Assert.True(theme.IsDark);
        Assert.Equal(["dark"], browser.Writes);

        // Already the saved value: the cookie is left as it is.
        await theme.ApplySavedAsync("dark");
        Assert.Single(browser.Writes);
    }

    [Fact]
    public async Task UserChoice_IsReported_AndBeatsALateSavedMode()
    {
        var browser = new ThemeBrowser("system");
        var theme = new ThemeState(browser);
        await theme.LoadAsync();
        var chosen = new List<string>();
        theme.Chosen += mode => { chosen.Add(mode); return Task.CompletedTask; };

        await theme.SetAsync("dark");
        Assert.Equal(["dark"], chosen);

        await theme.ApplySavedAsync("light");
        Assert.Equal("dark", theme.Mode);
        Assert.Equal(["dark"], browser.Writes);
        Assert.Equal(["dark"], chosen); // applying the saved mode is not a new choice
    }

    [Fact]
    public async Task SavedModeIsIgnoredBeforeTheBrowserStateLoads()
    {
        var browser = new ThemeBrowser("system");
        var theme = new ThemeState(browser);
        await theme.ApplySavedAsync("dark");
        Assert.Empty(browser.Writes);
        Assert.Equal("system", theme.Mode);
    }

    [Fact]
    public async Task ThemeSave_OnlyForSignedInAccount_AndDoesNotNotifyEditors()
    {
        var service = new ThemeService();
        var anonymous = new DisplayPreferenceState(service, new PresentationBrowser());
        await anonymous.InitializeAsync(false, default);
        Assert.False(anonymous.AccountLoaded);
        await anonymous.SaveThemeModeAsync("dark", default);
        Assert.Equal(0, service.ThemeSaves);

        var state = new DisplayPreferenceState(service, new PresentationBrowser());
        await state.InitializeAsync(true, default);
        Assert.True(state.AccountLoaded);
        Assert.Equal("light", state.Effective.Preference.ThemeMode);
        var changes = 0;
        state.Changed += () => changes++;
        var units = state.Effective.Preference with { ThemeMode = null };

        await state.SaveThemeModeAsync("dark", default);
        Assert.Equal(["dark"], service.Saved);
        Assert.Equal("dark", state.Effective.Preference.ThemeMode);
        Assert.Equal(units, state.Effective.Preference with { ThemeMode = null });
        Assert.Equal(0, changes);

        state.ResetForAuthenticationChange();
        Assert.False(state.AccountLoaded);
    }

    private sealed class ThemeService : IDisplayPreferenceService
    {
        public int ThemeSaves => Saved.Count;
        public List<string> Saved { get; } = [];
        public Task<DisplayPreferenceDTO> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DisplayPreferenceDTO("ft", "mph", "utc", null, "en", "light"));
        public Task<DisplayPreferenceDTO> SaveAsync(UpdateDisplayPreferenceRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<DisplayPreferenceDTO> SaveThemeModeAsync(string themeMode, CancellationToken cancellationToken = default)
        {
            Saved.Add(themeMode);
            return Task.FromResult(new DisplayPreferenceDTO("ft", "mph", "utc", null, "en", themeMode));
        }
        public Task<IReadOnlyList<TimeZoneOptionDTO>> GetTimeZonesAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    /// <summary>Stands in for wwwroot/theme.js; the system preference is light.</summary>
    private sealed class ThemeBrowser(string mode) : IJSRuntime
    {
        private string _mode = mode;
        public List<string> Writes { get; } = [];
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => InvokeAsync<TValue>(identifier, default, args);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            switch (identifier)
            {
                case "velotimeTheme.state":
                    return ValueTask.FromResult(JsonSerializer.Deserialize<TValue>(
                        $$"""{"Mode":"{{_mode}}","Dark":{{(_mode == "dark" ? "true" : "false")}}}""")!);
                case "velotimeTheme.set":
                    _mode = (string)args![0]!;
                    Writes.Add(_mode);
                    return ValueTask.FromResult((TValue)(object)(_mode == "dark"));
                case "velotimeTheme.watch":
                    return ValueTask.FromResult(default(TValue)!);
                default:
                    throw new NotSupportedException(identifier);
            }
        }
    }

    private sealed class PresentationBrowser : IJSRuntime, IJSObjectReference
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => InvokeAsync<TValue>(identifier, default, args);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            identifier == "import"
                ? ValueTask.FromResult((TValue)(object)this)
                : ValueTask.FromResult(JsonSerializer.Deserialize<TValue>("""{"TimeZone":"Europe/Oslo","Locale":"nb-NO"}""")!);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
