using System.Text;
using System.Xml.Linq;
using VeloTime.Module.Displays.Assets;

namespace VeloTime.Module.Displays.Api.Test;

public sealed class SvgSanitizerTests
{
    private static (string Svg, SanitizedSvg Result) Clean(string body, string attributes = "viewBox=\"0 0 120 40\"")
    {
        var result = SvgSanitizer.Sanitize(TestImages.Svg(body, attributes));
        return (Encoding.UTF8.GetString(result.Bytes), result);
    }

    private static void AssertNoneOf(string svg, params string[] fragments)
    {
        foreach (var fragment in fragments) Assert.DoesNotContain(fragment, svg, StringComparison.OrdinalIgnoreCase);
        _ = XDocument.Parse(svg); // still well-formed
    }

    [Fact]
    public void CleanSvgIsKeptAndReportsNothing()
    {
        var (svg, result) = Clean("<defs><linearGradient id=\"g\"/></defs><rect fill=\"url(#g)\" width=\"10\" height=\"10\"/><use href=\"#g\"/>");
        Assert.Empty(result.Removed);
        Assert.Contains("url(#g)", svg);
        Assert.Contains("href=\"#g\"", svg);
        Assert.Equal((120, 40), (result.Width, result.Height));
    }

    [Theory]
    [InlineData("<script>alert(1)</script>", "<script")]
    [InlineData("<script xlink:href=\"https://evil.example/x.js\"/>", "evil.example")]
    [InlineData("<SCRIPT>alert(1)</SCRIPT>", "alert(1)")]
    [InlineData("<foreignObject><div xmlns=\"http://www.w3.org/1999/xhtml\"><img src=\"x\" onerror=\"alert(1)\"/></div></foreignObject>", "foreignObject")]
    [InlineData("<html:script xmlns:html=\"http://www.w3.org/1999/xhtml\">alert(1)</html:script>", "alert(1)")]
    [InlineData("<iframe src=\"https://evil.example\"/>", "iframe")]
    [InlineData("<embed src=\"https://evil.example\"/>", "embed")]
    [InlineData("<object data=\"https://evil.example\"/>", "object")]
    [InlineData("<handler type=\"application/ecmascript\">alert(1)</handler>", "alert(1)")]
    public void ScriptAndEmbeddingElementsAreRemoved(string body, string forbidden)
    {
        var (svg, result) = Clean(body);
        AssertNoneOf(svg, forbidden);
        Assert.NotEmpty(result.Removed);
    }

    [Theory]
    [InlineData("<rect onclick=\"alert(1)\" width=\"1\" height=\"1\"/>")]
    [InlineData("<rect ONMOUSEOVER=\"alert(1)\" width=\"1\" height=\"1\"/>")]
    [InlineData("<animate onbegin=\"alert(1)\" attributeName=\"x\" to=\"1\"/>")]
    public void EventAttributesAreRemoved(string body)
    {
        var (svg, result) = Clean(body);
        AssertNoneOf(svg, "alert(1)");
        Assert.Contains("event attributes (on*)", result.Removed);
    }

    [Fact]
    public void RootEventAttributeIsRemoved()
    {
        var (svg, result) = Clean("", "viewBox=\"0 0 1 1\" onload=\"alert(1)\"");
        AssertNoneOf(svg, "onload");
        Assert.NotEmpty(result.Removed);
    }

    [Theory]
    [InlineData("<a href=\"javascript:alert(1)\"><text>x</text></a>")]
    [InlineData("<a xlink:href=\"javascript:alert(1)\"><text>x</text></a>")]
    [InlineData("<a href=\" java&#x09;script:alert(1)\"><text>x</text></a>")]
    [InlineData("<a href=\"&#106;avascript:alert(1)\"><text>x</text></a>")]
    [InlineData("<a href=\"vbscript:msgbox(1)\"><text>x</text></a>")]
    [InlineData("<image href=\"https://evil.example/track.png\" width=\"1\" height=\"1\"/>")]
    [InlineData("<image xlink:href=\"//evil.example/track.png\" width=\"1\" height=\"1\"/>")]
    [InlineData("<image href=\"data:image/svg+xml;base64,PHN2Zz48L3N2Zz4=\" width=\"1\" height=\"1\"/>")]
    [InlineData("<image href=\"data:text/html,&lt;script&gt;alert(1)&lt;/script&gt;\" width=\"1\" height=\"1\"/>")]
    [InlineData("<use href=\"https://evil.example/sprite.svg#icon\"/>")]
    [InlineData("<use xlink:href=\"sprite.svg#icon\"/>")]
    [InlineData("<filter id=\"f\"><feImage href=\"https://evil.example/x.png\"/></filter>")]
    public void ScriptUrlsAndExternalReferencesAreRemoved(string body)
    {
        var (svg, result) = Clean(body);
        AssertNoneOf(svg, "javascript", "vbscript", "evil.example", "sprite.svg", "svg+xml", "text/html");
        Assert.NotEmpty(result.Removed);
    }

    [Theory]
    [InlineData("data:image/png;base64,iVBORw0KGgo=")]
    [InlineData("data:image/jpeg;base64,/9j/4AAQ")]
    [InlineData("data:image/webp;base64,UklGRg==")]
    public void InlineRasterImagesAreKept(string href)
    {
        var (svg, result) = Clean($"<image href=\"{href}\" width=\"1\" height=\"1\"/>");
        Assert.Contains(href, svg);
        Assert.Empty(result.Removed);
    }

    [Theory]
    [InlineData("<set attributeName=\"href\" to=\"javascript:alert(1)\"/>")]
    [InlineData("<a><animate attributeName=\"xlink:href\" values=\"https://evil.example\"/><text>x</text></a>")]
    [InlineData("<rect width=\"1\" height=\"1\"><set attributeName=\"onclick\" to=\"alert(1)\"/></rect>")]
    [InlineData("<rect width=\"1\" height=\"1\"><animate attributeName=\"fill\" values=\"javascript:alert(1)\"/></rect>")]
    public void AnimationsTargetingHrefOrEventsAreRemoved(string body)
    {
        var (svg, result) = Clean(body);
        AssertNoneOf(svg, "javascript", "evil.example", "alert(1)");
        Assert.NotEmpty(result.Removed);
    }

    [Fact]
    public void HarmlessAnimationIsKept()
    {
        var (svg, result) = Clean("<rect width=\"1\" height=\"1\"><animate attributeName=\"opacity\" values=\"0;1\" dur=\"1s\"/></rect>");
        Assert.Contains("<animate", svg);
        Assert.Empty(result.Removed);
    }

    [Theory]
    [InlineData("<style>@import url(https://evil.example/x.css); rect { fill: red }</style>")]
    [InlineData("<style>@import 'https://evil.example/x.css';</style>")]
    [InlineData("<style>rect { fill: url(https://evil.example/x.svg#p) }</style>")]
    [InlineData("<style>rect { background: url( \"//evil.example/x.png\" ) }</style>")]
    [InlineData("<style><![CDATA[rect { background-image: url('https://evil.example/x.png') }]]></style>")]
    [InlineData("<style>rect { background: \\75 rl(https://evil.example/x.png) }</style>")]
    [InlineData("<style>@\\69mport 'https://evil.example/x.css';</style>")]
    [InlineData("<style>@im/**/port 'https://evil.example/x.css';</style>")]
    [InlineData("<style>@font-face { font-family: x; src: url(https://evil.example/f.woff) }</style>")]
    [InlineData("<style>rect { background: image-set('https://evil.example/x.png' 1x) }</style>")]
    [InlineData("<rect width=\"1\" height=\"1\" style=\"fill: url(https://evil.example/p)\"/>")]
    [InlineData("<rect width=\"1\" height=\"1\" fill=\"url(https://evil.example/p)\"/>")]
    [InlineData("<rect width=\"1\" height=\"1\" style=\"background:\\75rl(https://evil.example/p)\"/>")]
    public void ExternalCssReferencesAreRemoved(string body)
    {
        var (svg, result) = Clean(body);
        AssertNoneOf(svg, "evil.example", "@import");
        Assert.NotEmpty(result.Removed);
    }

    [Fact]
    public void SafeStyleIsKept()
    {
        var (svg, result) = Clean("<style>rect { fill: url(#g); stroke: #000 }</style><rect class=\"a\" style=\"opacity:.5\" width=\"1\" height=\"1\"/>");
        Assert.Contains("fill: url(#g)", svg);
        Assert.Contains("opacity:.5", svg);
        Assert.Empty(result.Removed);
    }

    [Fact]
    public void ProcessingInstructionsAndXmlBaseAreRemoved()
    {
        var bytes = Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\"?><?xml-stylesheet href=\"https://evil.example/x.css\"?>" +
            "<svg xmlns=\"http://www.w3.org/2000/svg\" xml:base=\"https://evil.example/\" viewBox=\"0 0 1 1\"><!-- c --><rect width=\"1\" height=\"1\"/></svg>");
        var result = SvgSanitizer.Sanitize(bytes);
        var svg = Encoding.UTF8.GetString(result.Bytes);
        AssertNoneOf(svg, "evil.example", "xml-stylesheet", "<!--");
        Assert.Contains("<?xml-stylesheet?>", result.Removed);
        Assert.Contains("xml:base", result.Removed);
    }

    [Theory]
    [InlineData("<!DOCTYPE svg [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1 1\"><text>&x;</text></svg>")]
    [InlineData("<!DOCTYPE svg [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\">]><svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1 1\"><text>&b;</text></svg>")]
    public void EntityDefinitionsAreRefused(string xml)
    {
        var e = Assert.Throws<AssetRejectedException>(() => SvgSanitizer.Sanitize(Encoding.UTF8.GetBytes(xml)));
        Assert.Equal(AssetRejections.Malformed, e.Code);
    }

    [Fact]
    public void ExternalDocumentTypeIsDroppedWithoutBeingFetched()
    {
        var xml = "<?xml version=\"1.0\"?><!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://evil.example/svg11.dtd\"><svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 4 2\"><rect width=\"1\" height=\"1\"/></svg>";
        var result = SvgSanitizer.Sanitize(Encoding.UTF8.GetBytes(xml));
        var svg = Encoding.UTF8.GetString(result.Bytes);
        Assert.DoesNotContain("DOCTYPE", svg);
        Assert.DoesNotContain("evil.example", svg);
        Assert.Contains("<rect", svg);
        Assert.Equal(4, result.Width);
        Assert.Equal(2, result.Height);
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1 1\"><rect></svg>", AssetRejections.Malformed)]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1 1\">", AssetRejections.Malformed)]
    [InlineData("<html><body><svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1 1\"/></body></html>", AssetRejections.NotSvg)]
    [InlineData("<svg viewBox=\"0 0 1 1\"/>", AssetRejections.NotSvg)]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"/>", AssetRejections.NoSize)]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100%\" height=\"100%\"/>", AssetRejections.NoSize)]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 0 10\"/>", AssetRejections.InvalidSize)]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 -5 10\"/>", AssetRejections.InvalidSize)]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 99999 10\"/>", AssetRejections.InvalidSize)]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"nonsense\"/>", AssetRejections.InvalidSize)]
    public void UnusableDocumentsAreRefused(string xml, string code)
    {
        var e = Assert.Throws<AssetRejectedException>(() => SvgSanitizer.Sanitize(Encoding.UTF8.GetBytes(xml)));
        Assert.Equal(code, e.Code);
    }

    [Theory]
    [InlineData("viewBox=\"0 0 120.5 40\"", 121, 40)]
    [InlineData("viewBox=\"0,0,64,32\"", 64, 32)]
    [InlineData("viewBox=\"0 0 10 10\" width=\"500\" height=\"500\"", 10, 10)]
    [InlineData("width=\"300\" height=\"150\"", 300, 150)]
    [InlineData("width=\"300px\" height=\"150.2px\"", 300, 151)]
    public void SizeComesFromViewBoxThenWidthAndHeight(string attributes, int width, int height)
    {
        var (_, result) = Clean("", attributes);
        Assert.Equal((width, height), (result.Width, result.Height));
    }

    [Fact]
    public void Utf8ByteOrderMarkIsAccepted()
    {
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. TestImages.Svg()];
        Assert.True(SvgSanitizer.LooksLikeXml(bytes));
        Assert.Equal(120, SvgSanitizer.Sanitize(bytes).Width);
    }

    [Fact]
    public void NestedHostileContentIsRemovedOnce()
    {
        var (svg, result) = Clean("<g onclick=\"a()\"><foreignObject><script>b()</script></foreignObject><a href=\"javascript:c()\"><text>t</text></a></g>");
        AssertNoneOf(svg, "a()", "b()", "c()", "foreignObject", "script");
        Assert.Contains("<foreignObject>", result.Removed);
        Assert.Contains("<text>t</text>", svg);
    }
}
