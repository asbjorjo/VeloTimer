using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.WebUI.Mud.Client.About;
using VeloTime.WebUI.Mud.Client.Pages.About;
using VeloTime.WebUI.Mud.Client.Privacy;

namespace VeloTime.Platform.Test;

/// <summary>The terms page names the company that runs VeloTime and states the terms in the UI language.</summary>
public sealed class TermsPageTests
{
    [Theory]
    [InlineData("en", "The facilities pay a maintenance fee", "without guarantees", "We do not sell your data")]
    [InlineData("nb-NO", "Anleggene betaler en vedlikeholdsavgift", "uten garantier", "Vi selger ikke opplysningene dine")]
    public async Task TermsPage_NamesTheOperatorAndStatesTheTerms(string culture, string payment, string guarantee, string data)
    {
        var html = await Render(culture);
        Assert.Contains(PlatformOperator.Name, html);
        Assert.Contains(PlatformOperator.OrganisationNumber, html);
        Assert.Contains($"href=\"{PlatformOperator.RegisterUrl}\"", html);
        Assert.Contains($"mailto:{PrivacyContact.Email}", html);
        Assert.Contains("href=\"about/privacy\"", html);
        Assert.Contains(payment, html);
        Assert.Contains(guarantee, html);
        Assert.Contains(data, html);
        // A missing resource renders its key.
        Assert.DoesNotContain(">Terms", html.Replace(">Terms</h1>", ""));
    }

    private static async Task<string> Render(string culture)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var previous = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            // Decode: the renderer encodes "&" in the company name and non-ASCII letters.
            return WebUtility.HtmlDecode(await renderer.Dispatcher.InvokeAsync(async () =>
                (await renderer.RenderComponentAsync<Terms>()).ToHtmlString()));
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = previous; }
    }
}
