using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace VeloTime.WebUI.Mud.Client.Components.Displays;

/// <summary>
/// The text panel's tiny markup: <c>**bold**</c>, <c>*italic*</c> and line breaks. Everything else is text, rendered
/// through Blazor's escaping; markers without a closing partner on the same line stay literal. No HTML is ever passed
/// through.
/// </summary>
public static class DisplayRichText
{
    /// <summary>A run of text (Tag null) or a strong/em element with children.</summary>
    public sealed record Node(string? Text, string? Tag = null, IReadOnlyList<Node>? Children = null);

    /// <summary>One node list per line (CRLF, CR and LF all break).</summary>
    public static IReadOnlyList<IReadOnlyList<Node>> Parse(string? text) =>
        (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Select(line => (IReadOnlyList<Node>)Inline(line, bold: false, italic: false)).ToArray();

    private static List<Node> Inline(string s, bool bold, bool italic)
    {
        var nodes = new List<Node>();
        var buffer = new System.Text.StringBuilder();
        var i = 0;
        while (i < s.Length)
        {
            if (!bold && At(s, i, "**"))
            {
                var close = s.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    Flush();
                    nodes.Add(new(null, "strong", Inline(s[(i + 2)..close], true, italic)));
                    i = close + 2;
                    continue;
                }
                buffer.Append("**");
                i += 2;
                continue;
            }
            else if (!italic && s[i] == '*' && !At(s, i, "**"))
            {
                var close = ClosingItalic(s, i + 1);
                if (close > i + 1)
                {
                    Flush();
                    nodes.Add(new(null, "em", Inline(s[(i + 1)..close], bold, true)));
                    i = close + 1;
                    continue;
                }
            }
            buffer.Append(s[i]);
            i++;
        }
        Flush();
        return nodes;

        void Flush()
        {
            if (buffer.Length == 0) return;
            nodes.Add(new(buffer.ToString()));
            buffer.Clear();
        }
    }

    private static bool At(string s, int index, string marker) =>
        string.CompareOrdinal(s, index, marker, 0, marker.Length) == 0;

    /// <summary>The next single <c>*</c>, skipping <c>**</c> pairs (bold inside italic).</summary>
    private static int ClosingItalic(string s, int from)
    {
        for (var j = from; j < s.Length; j++)
        {
            if (At(s, j, "**")) { j++; continue; }
            if (s[j] == '*') return j;
        }
        return -1;
    }

    public static RenderFragment Render(string? text) => builder =>
    {
        var seq = 0;
        var lines = Parse(text);
        for (var line = 0; line < lines.Count; line++)
        {
            if (line > 0) { builder.OpenElement(seq++, "br"); builder.CloseElement(); }
            Write(builder, lines[line], ref seq);
        }
    };

    private static void Write(RenderTreeBuilder builder, IReadOnlyList<Node> nodes, ref int seq)
    {
        foreach (var node in nodes)
        {
            if (node.Tag is null) { builder.AddContent(seq++, node.Text); continue; }
            builder.OpenElement(seq++, node.Tag);
            Write(builder, node.Children ?? [], ref seq);
            builder.CloseElement();
        }
    }
}
