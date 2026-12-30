using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Nebra.Doc;

/// <summary>
/// Renders the Markdown of doc comments as HTML: headings, paragraphs, lists, tables, quotes, code
/// fences, emphasis, code spans, links and images. HTML in the text is shown as it is written.
/// </summary>
internal static partial class MarkdownHtml
{
    /// <summary>Whether a line opens or closes a code fence.</summary>
    public static bool IsFence(string line) => Fence().IsMatch(line);

    public static string Render(string markdown)
    {
        var html = new StringBuilder();
        RenderBlocks(markdown.Replace("\r\n", "\n").Split('\n'), html, isTight: false);
        return html.ToString().TrimEnd('\n');
    }

    [GeneratedRegex(@"^\s*(?<marks>`{3,}|~{3,})\s*(?<language>[^`\s]*)[^`]*$")]
    private static partial Regex Fence();

    [GeneratedRegex(@"^ {0,3}(?<marks>#{1,6})\s+(?<text>.*?)\s*#*$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^ {0,3}([-*_])(?:\s*\1){2,}\s*$")]
    private static partial Regex Rule();

    [GeneratedRegex(@"^(?<indent>\s*)(?<marker>[-*+]|(?<number>\d{1,9})[.)])(?<space>\s+)(?=\S)")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"^\s*\|?\s*:?-+:?\s*(?:\|\s*:?-+:?\s*)*\|?\s*$")]
    private static partial Regex TableDivider();

    #region Blocks

    /// <param name="lines">The lines to render.</param>
    /// <param name="html">Receives the result.</param>
    /// <param name="isTight">Whether paragraphs are written without an element of their own, as in a list without empty lines.</param>
    private static void RenderBlocks(IReadOnlyList<string> lines, StringBuilder html, bool isTight)
    {
        var index = 0;
        while (index < lines.Count)
        {
            var line = lines[index];
            if (string.IsNullOrWhiteSpace(line)) index++;
            else if (IsFence(line)) index = RenderFence(lines, index, html);
            else if (Heading().Match(line) is { Success: true } heading)
            {
                var level = heading.Groups["marks"].Length;
                html.Append($"<h{level}>{RenderInline(heading.Groups["text"].Value)}</h{level}>\n");
                index++;
            }
            else if (Rule().IsMatch(line))
            {
                html.Append("<hr>\n");
                index++;
            }
            else if (line.TrimStart().StartsWith('>')) index = RenderQuote(lines, index, html);
            else if (ListItem().IsMatch(line)) index = RenderList(lines, index, html);
            else if (IsTable(lines, index)) index = RenderTable(lines, index, html);
            else index = RenderParagraph(lines, index, html, isTight);
        }
    }

    private static bool IsTable(IReadOnlyList<string> lines, int index) =>
        lines[index].Contains('|') && index + 1 < lines.Count && lines[index + 1].Contains('|') && TableDivider().IsMatch(lines[index + 1]);

    private static bool StartsBlock(IReadOnlyList<string> lines, int index)
    {
        var line = lines[index];
        return string.IsNullOrWhiteSpace(line) || IsFence(line) || Heading().IsMatch(line) || Rule().IsMatch(line)
            || line.TrimStart().StartsWith('>') || ListItem().IsMatch(line) || IsTable(lines, index);
    }

    private static int RenderParagraph(IReadOnlyList<string> lines, int index, StringBuilder html, bool isTight)
    {
        var text = new List<string>();
        do text.Add(lines[index++].TrimStart());
        while (index < lines.Count && !StartsBlock(lines, index));

        var content = RenderInline(string.Join('\n', text));
        html.Append(isTight ? content + "\n" : $"<p>{content}</p>\n");
        return index;
    }

    private static int RenderFence(IReadOnlyList<string> lines, int index, StringBuilder html)
    {
        var opening = Fence().Match(lines[index]);
        var marks = opening.Groups["marks"].Value;
        var language = opening.Groups["language"].Value;
        var indentation = lines[index].Length - lines[index].TrimStart().Length;

        var code = new List<string>();
        for (index++; index < lines.Count; index++)
        {
            var closing = lines[index].Trim();
            if (closing.Length >= marks.Length && closing.All(character => character == marks[0]))
            {
                index++;
                break;
            }

            code.Add(WithoutIndentation(lines[index], indentation));
        }

        html.Append(language.Length > 0 ? $"<pre><code class=\"language-{Escape(language)}\">" : "<pre><code>")
            .Append(Escape(string.Join('\n', code))).Append("</code></pre>\n");
        return index;
    }

    private static string WithoutIndentation(string line, int width)
    {
        var indentation = line.Length - line.TrimStart().Length;
        return line[Math.Min(indentation, width)..];
    }

    private static int RenderQuote(IReadOnlyList<string> lines, int index, StringBuilder html)
    {
        var content = new List<string>();
        for (; index < lines.Count && lines[index].TrimStart().StartsWith('>'); index++)
        {
            var text = lines[index].TrimStart()[1..];
            content.Add(text.StartsWith(' ') ? text[1..] : text);
        }

        html.Append("<blockquote>\n");
        RenderBlocks(content, html, isTight: false);
        html.Append("</blockquote>\n");
        return index;
    }

    private static int RenderList(IReadOnlyList<string> lines, int index, StringBuilder html)
    {
        var first = ListItem().Match(lines[index]);
        var isOrdered = first.Groups["number"].Success;
        var indentation = first.Groups["indent"].Length;
        var items = new List<List<string>>();
        var isTight = true;

        while (index < lines.Count)
        {
            var match = ListItem().Match(lines[index]);
            if (!match.Success || match.Groups["number"].Success != isOrdered || match.Groups["indent"].Length != indentation) break;

            var width = match.Length;
            var item = new List<string> { lines[index][width..] };
            for (index++; index < lines.Count; index++)
            {
                var line = lines[index];
                if (string.IsNullOrWhiteSpace(line))
                {
                    if (index + 1 >= lines.Count || !BelongsToList(lines[index + 1], indentation)) break;
                    if (IndentationOf(lines[index + 1]) <= indentation || !ListItem().IsMatch(lines[index + 1])) isTight = false;
                    item.Add("");
                }
                else if (IndentationOf(line) > indentation) item.Add(WithoutIndentation(line, width));
                else if (StartsBlock(lines, index)) break;
                else item.Add(line);
            }

            items.Add(item);
        }

        var element = isOrdered ? "ol" : "ul";
        var start = isOrdered && first.Groups["number"].Value != "1" ? $" start=\"{int.Parse(first.Groups["number"].Value)}\"" : "";
        html.Append($"<{element}{start}>\n");
        foreach (var item in items)
        {
            var content = new StringBuilder();
            RenderBlocks(item, content, isTight);
            html.Append("<li>").Append(content.ToString().TrimEnd('\n')).Append("</li>\n");
        }

        html.Append($"</{element}>\n");
        return index;
    }

    /// <summary>Whether a line behind an empty one still belongs to a list indented by <paramref name="indentation"/>.</summary>
    private static bool BelongsToList(string line, int indentation) =>
        !string.IsNullOrWhiteSpace(line) && (IndentationOf(line) > indentation || (ListItem().IsMatch(line) && IndentationOf(line) == indentation));

    private static int IndentationOf(string line) => line.Length - line.TrimStart().Length;

    private static int RenderTable(IReadOnlyList<string> lines, int index, StringBuilder html)
    {
        html.Append("<table>\n<thead>\n");
        AppendRow("th", lines[index]);
        html.Append("</thead>\n<tbody>\n");
        for (index += 2; index < lines.Count && lines[index].Contains('|'); index++) AppendRow("td", lines[index]);
        html.Append("</tbody>\n</table>\n");
        return index;

        void AppendRow(string cell, string line)
        {
            html.Append("<tr>");
            foreach (var text in CellSeparator().Split(line.Trim().Trim('|')))
                html.Append($"<{cell}>{RenderInline(text.Trim().Replace("\\|", "|"))}</{cell}>");
            html.Append("</tr>\n");
        }
    }

    [GeneratedRegex(@"(?<!\\)\|")]
    private static partial Regex CellSeparator();

    #endregion

    #region Inline

    [GeneratedRegex(
        """
        (?<ticks>`+)(?<code>.+?)(?<!`)\k<ticks>(?!`)
        | \\(?<escaped>[!-/:-@[-`{-~])
        | (?<image>!)?\[(?<label>(?:[^\[\]]|\[[^\[\]]*\])*)\]\((?<target>(?:[^()\s]|\([^()\s]*\))+)(?:\s+"[^"]*")?\)
        | (?<strongMark>\*\*|__)(?=\S)(?<strong>.+?)(?<=\S)\k<strongMark>(?![*_])
        | (?<![\w*])\*(?=[^\s*])(?<emphasis>.+?)(?<=[^\s*])\*(?!\*)
        | (?<!\w)_(?=[^\s_])(?<emphasis>.+?)(?<=[^\s_])_(?!\w)
        | ~~(?=\S)(?<removed>.+?)(?<=\S)~~
        | <?(?<address>https?://[^\s<>`]*[^\s<>`.,;:!?'")\]])>?
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.Singleline)]
    private static partial Regex InlineElement();

    /// <summary>Renders text without blocks: emphasis, code spans, links and images.</summary>
    public static string RenderInline(string text)
    {
        var html = new StringBuilder();
        var position = 0;
        foreach (Match match in InlineElement().Matches(text))
        {
            html.Append(Escape(text[position..match.Index])).Append(RenderElement(match));
            position = match.Index + match.Length;
        }

        return html.Append(Escape(text[position..])).ToString();
    }

    private static string RenderElement(Match match)
    {
        if (match.Groups["code"].Success) return $"<code>{Escape(CodeText(match.Groups["code"].Value))}</code>";
        if (match.Groups["escaped"].Success) return Escape(match.Groups["escaped"].Value);
        if (match.Groups["strong"].Success) return $"<strong>{RenderInline(match.Groups["strong"].Value)}</strong>";
        if (match.Groups["emphasis"].Success) return $"<em>{RenderInline(match.Groups["emphasis"].Value)}</em>";
        if (match.Groups["removed"].Success) return $"<del>{RenderInline(match.Groups["removed"].Value)}</del>";
        if (match.Groups["address"].Success) return Link(match.Groups["address"].Value, Escape(match.Groups["address"].Value));

        var target = match.Groups["target"].Value;
        var label = match.Groups["label"].Value;
        if (!IsSafe(target)) return Escape(match.Value);

        return match.Groups["image"].Success
            ? $"<img src=\"{Escape(target)}\" alt=\"{Escape(label)}\">"
            : Link(target, RenderInline(label));
    }

    private static string Link(string target, string label) => $"<a href=\"{Escape(target)}\">{label}</a>";

    /// <summary>A code span may be padded with one space on both sides so it can begin with a backtick.</summary>
    private static string CodeText(string text) =>
        text.Length > 2 && text.StartsWith(' ') && text.EndsWith(' ') && !string.IsNullOrWhiteSpace(text) ? text[1..^1] : text;

    /// <summary>Whether a link leads to a page, not to a script.</summary>
    private static bool IsSafe(string target)
    {
        var scheme = target.IndexOf(':');
        return scheme < 0 || target.IndexOfAny(['/', '#', '?']) is >= 0 and var other && other < scheme
            || target[..scheme].ToLowerInvariant() is "http" or "https" or "mailto";
    }

    private static string Escape(string text) => WebUtility.HtmlEncode(text);

    #endregion
}
