using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using VeloTime.Module.Displays.Interface;

namespace VeloTime.Module.Displays.Assets;

public sealed record SanitizedSvg(byte[] Bytes, int Width, int Height, IReadOnlyList<string> Removed);

/// <summary>
/// Sanitizes an uploaded SVG (docs/info-screens-plan.md, "SVG"). The document is parsed as XML with DTDs prohibited
/// and no resolver, so entities and external documents are never loaded. Then it removes script-capable and
/// embedding elements, elements outside the SVG namespace, processing instructions (xml-stylesheet), event
/// attributes, script URLs, any href that is not a #fragment or a data: PNG/JPEG/WebP image, xml:base, external
/// url() and @import in CSS, and animations that target href or event attributes. Assets are always shown through
/// &lt;img&gt; and served with a restrictive CSP; this is defence in depth.
/// </summary>
public static partial class SvgSanitizer
{
    public const string SvgNamespace = "http://www.w3.org/2000/svg";

    private static readonly HashSet<string> RemovedElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "foreignObject", "iframe", "embed", "object", "frame", "frameset", "applet", "handler", "listener",
        "link", "meta", "base", "audio", "video", "canvas"
    };

    private static readonly HashSet<string> AnimationElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "animate", "animateMotion", "animateTransform", "animateColor", "set", "discard"
    };

    [GeneratedRegex(@"^data:image/(png|jpeg|webp)[;,]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RasterDataUrl();

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex CssComment();

    [GeneratedRegex(@"@import\b[^;]*;?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CssImport();

    [GeneratedRegex(@"url\(\s*(?<quote>['""]?)(?<target>[^'"")]*)\k<quote>\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CssUrl();

    [GeneratedRegex(@"^\s*(?<value>\d+(\.\d+)?|\.\d+)([eE][+-]?\d+)?\s*(px)?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Length();

    /// <summary>True when the first non-whitespace character (after an optional UTF-8 BOM) is '&lt;'.</summary>
    public static bool LooksLikeXml(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) content = content[3..];
        foreach (var b in content)
        {
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') continue;
            return b == (byte)'<';
        }
        return false;
    }

    public static SanitizedSvg Sanitize(byte[] content)
    {
        var document = Parse(content);
        var root = document.Root!;
        if (root.Name != XName.Get("svg", SvgNamespace)) throw new AssetRejectedException(AssetRejections.NotSvg);

        var removed = new List<string>();
        void Note(string what)
        {
            if (!removed.Contains(what)) removed.Add(what);
        }

        foreach (var instruction in document.DescendantNodes().OfType<XProcessingInstruction>().ToList())
        {
            instruction.Remove();
            Note($"<?{instruction.Target}?>");
        }

        foreach (var element in root.DescendantsAndSelf().ToList())
        {
            if (element.Document is null) continue; // inside an element removed earlier
            var local = element.Name.LocalName;
            if (element != root && (element.Name.Namespace != SvgNamespace || RemovedElements.Contains(local)))
            {
                element.Remove();
                Note($"<{local}>");
                continue;
            }
            if (AnimationElements.Contains(local) && IsDangerousAnimation(element))
            {
                element.Remove();
                Note($"<{local}> targeting href or events");
                continue;
            }
            if (string.Equals(local, "style", StringComparison.OrdinalIgnoreCase))
            {
                var css = element.Value;
                var clean = SanitizeCss(css, Note);
                if (clean != css)
                {
                    element.RemoveNodes();
                    if (clean.Length > 0) element.Add(new XText(clean));
                }
            }
            foreach (var attribute in element.Attributes().ToList())
            {
                if (attribute.IsNamespaceDeclaration) continue;
                var name = attribute.Name.LocalName;
                if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase))
                {
                    attribute.Remove();
                    Note("event attributes (on*)");
                }
                else if (string.Equals(name, "href", StringComparison.OrdinalIgnoreCase))
                {
                    if (!IsAllowedReference(attribute.Value))
                    {
                        attribute.Remove();
                        Note("external or script href");
                    }
                }
                else if (attribute.Name == XNamespace.Xml + "base")
                {
                    attribute.Remove();
                    Note("xml:base");
                }
                else if (IsScriptUrl(attribute.Value))
                {
                    attribute.Remove();
                    Note("script URL");
                }
                else if (string.Equals(name, "style", StringComparison.OrdinalIgnoreCase) || attribute.Value.Contains("url(", StringComparison.OrdinalIgnoreCase))
                {
                    var clean = SanitizeCss(attribute.Value, Note);
                    if (clean.Length == 0) attribute.Remove();
                    else if (clean != attribute.Value) attribute.Value = clean;
                }
            }
        }

        var (width, height) = Size(root);
        return new(Serialize(document), width, height, removed);
    }

    private static XDocument Parse(byte[] content)
    {
        var settings = new XmlReaderSettings
        {
            // Ignore (not Parse): a DOCTYPE, common in editor exports, is skipped and never resolved;
            // any entity it would have defined is then undefined, so the document is refused.
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = false,
            MaxCharactersFromEntities = 1_024,
            MaxCharactersInDocument = 4L * DisplayLimits.MaximumAssetBytes,
            CloseInput = true
        };
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(content, writable: false), settings);
            return XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException)
        {
            throw new AssetRejectedException(AssetRejections.Malformed);
        }
        catch (DecoderFallbackException)
        {
            throw new AssetRejectedException(AssetRejections.Malformed);
        }
    }

    /// <summary>Only same-document fragments and inline PNG/JPEG/WebP data URLs.</summary>
    public static bool IsAllowedReference(string value)
    {
        var compact = Compact(value);
        if (compact.StartsWith('#')) return compact.Length > 1 && !compact.Contains(':');
        return RasterDataUrl().IsMatch(compact);
    }

    private static bool IsScriptUrl(string value)
    {
        var compact = Compact(value).ToLowerInvariant();
        return compact.Contains("javascript:") || compact.Contains("vbscript:") || compact.Contains("data:text/html");
    }

    private static bool IsDangerousAnimation(XElement element)
    {
        var target = element.Attributes().FirstOrDefault(a => a.Name.LocalName == "attributeName")?.Value.Trim() ?? "";
        var targetLocal = target.Contains(':') ? target[(target.IndexOf(':') + 1)..] : target;
        if (targetLocal.Equals("href", StringComparison.OrdinalIgnoreCase) || targetLocal.StartsWith("on", StringComparison.OrdinalIgnoreCase))
            return true;
        return element.Attributes().Any(a => a.Name.LocalName is "values" or "from" or "to" or "by" && IsScriptUrl(a.Value));
    }

    /// <summary>
    /// Removes @import and url() with anything but a #fragment. CSS with escapes (which can spell url or import) or
    /// with other URL-taking constructs is dropped whole.
    /// </summary>
    private static string SanitizeCss(string css, Action<string> note)
    {
        if (css.Contains('\\') || css.Contains("image-set", StringComparison.OrdinalIgnoreCase) ||
            css.Contains("src(", StringComparison.OrdinalIgnoreCase) || css.Contains("@font-face", StringComparison.OrdinalIgnoreCase) ||
            css.Contains("expression(", StringComparison.OrdinalIgnoreCase) || IsScriptUrl(css))
        {
            note("unsafe CSS");
            return "";
        }
        var clean = CssComment().Replace(css, "");
        if (CssImport().IsMatch(clean))
        {
            clean = CssImport().Replace(clean, "");
            note("CSS @import");
        }
        clean = CssUrl().Replace(clean, match =>
        {
            if (match.Groups["target"].Value.Trim() is ['#', _, ..] target && !target.Contains(':')) return match.Value;
            note("external CSS url()");
            return "none";
        });
        // Only the fragment url()s kept above may remain; anything else (an unterminated or odd url) drops the CSS.
        var rest = CssUrl().Replace(clean, "");
        if (rest.Contains("url(", StringComparison.OrdinalIgnoreCase) || rest.Contains("@import", StringComparison.OrdinalIgnoreCase))
        {
            note("unsafe CSS");
            return "";
        }
        return clean == CssComment().Replace(css, "") ? css : clean;
    }

    private static string Compact(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
            if (c > ' ' && !char.IsWhiteSpace(c) && !char.IsControl(c)) builder.Append(c);
        return builder.ToString();
    }

    private static (int Width, int Height) Size(XElement root)
    {
        var viewBox = root.Attribute("viewBox")?.Value;
        if (viewBox is not null)
        {
            var parts = viewBox.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4 &&
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var w) &&
                double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var h))
                return (Pixels(w), Pixels(h));
            throw new AssetRejectedException(AssetRejections.InvalidSize);
        }
        if (Number(root.Attribute("width")?.Value) is { } width && Number(root.Attribute("height")?.Value) is { } height)
            return (Pixels(width), Pixels(height));
        throw new AssetRejectedException(AssetRejections.NoSize);
    }

    private static double? Number(string? value)
    {
        if (value is null) return null;
        var match = Length().Match(value);
        return match.Success && double.TryParse(value.Trim().TrimEnd('x', 'p').Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    private static int Pixels(double value)
    {
        if (!double.IsFinite(value) || value <= 0 || value > DisplayLimits.MaximumAssetDimension)
            throw new AssetRejectedException(AssetRejections.InvalidSize);
        return Math.Max(1, (int)Math.Ceiling(value));
    }

    private static byte[] Serialize(XDocument document)
    {
        using var stream = new MemoryStream();
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), OmitXmlDeclaration = true, Indent = false };
        using (var writer = XmlWriter.Create(stream, settings)) document.Root!.Save(writer);
        return stream.ToArray();
    }
}
