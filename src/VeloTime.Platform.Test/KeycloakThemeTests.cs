using System.Text.RegularExpressions;

namespace VeloTime.Platform.Test;

/// <summary>
/// The Keycloak sign-in theme (src/Keycloak.Theme) is plain files that Keycloak reads at runtime, so nothing else
/// checks them: keep both languages in step, and keep the theme's stylesheet on design tokens that exist.
/// </summary>
public sealed partial class KeycloakThemeTests
{
    private static readonly string[] ThemeRoot = ["src", "Keycloak.Theme", "velotime", "login"];

    [Fact]
    public void Messages_EveryVeloTimeTextHasANorwegianTranslation()
    {
        var english = Properties("messages", "messages_en.properties");
        var norwegian = Properties("messages", "messages_nb.properties");

        Assert.NotEmpty(english);
        Assert.All(english.Keys, key => Assert.True(norwegian.ContainsKey(key), $"messages_nb.properties lacks {key}"));
        Assert.Equal("VeloTime", english["loginTitleHtml"]);
        Assert.Equal("VeloTime", norwegian["loginTitleHtml"]);
    }

    [Fact]
    public void ThemeProperties_OfferEnglishAndNorwegianOnTopOfKeycloakV2()
    {
        var properties = Properties("theme.properties");

        Assert.Equal("keycloak.v2", properties["parent"]);
        Assert.Equal("en,nb", properties["locales"]);
        Assert.Contains("vt/velotime-tokens.css", properties["styles"].Split(' '));
        Assert.Equal("js/velotime.js", properties["scripts"]);
    }

    [Fact]
    public void Stylesheet_UsesOnlyDefinedTokens()
    {
        var tokens = TokenDefinition().Matches(Read("src", "Ui.Tokens", "wwwroot", "velotime-tokens.css"))
            .Select(match => match.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
        var stylesheet = Read([.. ThemeRoot, "resources", "css", "velotime.css"]);
        tokens.UnionWith(TokenDefinition().Matches(stylesheet).Select(match => match.Groups[1].Value));

        var used = TokenUse().Matches(stylesheet).Select(match => match.Groups[1].Value).Distinct().ToList();

        Assert.NotEmpty(used);
        Assert.All(used, token => Assert.Contains(token, tokens));
    }

    private static Dictionary<string, string> Properties(params string[] file) =>
        Read([.. ThemeRoot, .. file])
            .Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.Length > 0 && !line.StartsWith('#') && line.Contains('='))
            .Select(line => line.Split('=', 2))
            .ToDictionary(parts => parts[0].Trim(), parts => parts[1].Trim(), StringComparer.Ordinal);

    private static string Read(params string[] path)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "VeloTimer.sln")))
                return File.ReadAllText(Path.Combine([directory.FullName, .. path]));
        throw new InvalidOperationException("Could not locate the repository.");
    }

    [GeneratedRegex(@"(--vt-[a-z-]+)\s*:")]
    private static partial Regex TokenDefinition();

    [GeneratedRegex(@"var\((--vt-[a-z-]+)")]
    private static partial Regex TokenUse();
}
