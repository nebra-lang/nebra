using System.Text.RegularExpressions;
using Nebra.Diagnostics;

namespace Nebra.Doc;

/// <summary>
/// Extracts and parses LuaCATS-style documentation comments from raw source text.
///
/// Two surface forms are recognised, both directly above the declaration they document:
/// <list type="bullet">
///   <item>Stacks of contiguous <c>---</c> lines.</item>
///   <item>A block comment of the form <c>--[[ ... ]]</c> whose lines may be prefixed with
///   <c>*</c> or <c>--</c>.</item>
/// </list>
///
/// The text is Markdown and keeps its lines. The parser accepts the LuaLS syntax verbatim -
/// including tags whose role partly overlaps with Nebra's own grammar, such as the type of a
/// <c>@param</c> - so existing Lua docs paste in unchanged. Types are kept as text
/// (<see cref="DocParam.TypeText"/>) rather than parsed.
/// </summary>
public static partial class DocCommentParser
{
    private static readonly IReadOnlySet<string> NoTypes = new HashSet<string>();

    /// <summary>
    /// Returns the doc comment that immediately precedes the given line in the
    /// source, or null if no doc comment is found. <paramref name="targetLine"/>
    /// is 1-based, matching <see cref="Nebra.Diagnostics.TextSpan.StartLn"/>.
    /// </summary>
    public static DocComment? ExtractAt(string source, int targetLine) => ExtractAt(source.Split('\n'), targetLine);

    /// <summary>
    /// <see cref="ExtractAt(string, int)"/> over a source already split into lines, for callers
    /// that look up the comments of many declarations in the same file.
    /// </summary>
    /// <param name="knownTypes">The names of the types the source knows, which tell a type in a tag from its text.</param>
    public static DocComment? ExtractAt(string[] lines, int targetLine, IReadOnlySet<string>? knownTypes = null)
    {
        if (targetLine <= 1 || targetLine > lines.Length + 1) return null;

        var above = SkipAnnotations(lines, targetLine - 2);
        var collected = CollectLineDoc(lines, above) ?? CollectBlockDoc(lines, above);
        return collected == null ? null : Parse(collected, knownTypes);
    }

    /// <summary>
    /// The comment that belongs to the declaration at <paramref name="declaration"/>: the one
    /// directly above its line, unless another declaration begins that line.
    /// </summary>
    public static DocComment? ExtractFor(string[] lines, TextSpan declaration, IReadOnlySet<string>? knownTypes = null)
    {
        return BeginsLine(lines, declaration) ? ExtractAt(lines, declaration.StartLn, knownTypes) : null;
    }

    /// <summary>
    /// Returns the comment at the top of the source and the 1-based line behind it, or null when
    /// the source does not begin with one.
    /// </summary>
    public static (DocComment Doc, int NextLine)? ExtractFirst(string[] lines, IReadOnlySet<string>? knownTypes = null)
    {
        var first = Array.FindIndex(lines, line => !string.IsNullOrWhiteSpace(line) && !line.StartsWith("#!"));
        if (first < 0) return null;

        var last = first;
        while (last + 1 < lines.Length && IsDocLine(lines[last]) && IsDocLine(lines[last + 1])) last++;
        return CollectLineDoc(lines, last) is { } collected ? (Parse(collected, knownTypes), last + 2) : null;
    }

    /// <summary>
    /// Whether a line is one of a doc comment. Four dashes and more draw a line between sections
    /// in ordinary Lua code.
    /// </summary>
    private static bool IsDocLine(string line)
    {
        var text = line.TrimStart();
        return text.StartsWith("---") && !text.StartsWith("----");
    }

    private static List<string>? CollectLineDoc(string[] lines, int lastIndex)
    {
        var first = lastIndex;
        while (first >= 0 && IsDocLine(lines[first])) first--;
        if (first == lastIndex) return null;

        return lines[(first + 1)..(lastIndex + 1)].Select(line => WithoutSpace(line.Trim()[3..])).ToList();
    }

    private static List<string>? CollectBlockDoc(string[] lines, int lastIndex)
    {
        if (lastIndex < 0 || !lines[lastIndex].TrimEnd().EndsWith("]]")) return null;

        var first = lastIndex;
        while (first >= 0 && !lines[first].Contains("--[[", StringComparison.Ordinal)) first--;
        if (first < 0 || !lines[first].TrimStart().StartsWith("--[[")) return null;

        var text = string.Join('\n', lines[first..(lastIndex + 1)]).Trim()[4..];
        if (text.IndexOf("]]", StringComparison.Ordinal) != text.Length - 2) return null;

        var content = text[..^2].Split('\n').Select(line => line.TrimEnd()).ToList();
        var opening = content[0].Trim();
        var body = content.Skip(1).ToList();
        body = body.All(line => line.Length == 0 || BlockPrefix().IsMatch(line))
            ? body.Select(line => BlockPrefix().Replace(line, "", 1)).ToList()
            : Dedented(body);

        var collected = Trimmed([opening, .. body]);
        return collected.Count > 0 ? collected : null;
    }

    [GeneratedRegex(@"^\s*(\*|--)(?:\s|$)")]
    private static partial Regex BlockPrefix();

    private static string WithoutSpace(string text) => text.StartsWith(' ') ? text[1..] : text;

    private static List<string> Trimmed(IEnumerable<string> lines) => lines
        .SkipWhile(string.IsNullOrWhiteSpace).Reverse()
        .SkipWhile(string.IsNullOrWhiteSpace).Reverse().ToList();

    /// <summary>The lines without the indentation all of them share.</summary>
    private static List<string> Dedented(IReadOnlyList<string> lines)
    {
        var indentation = lines.Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line => line.Length - line.TrimStart().Length)
            .DefaultIfEmpty(0).Min();
        return lines.Select(line => string.IsNullOrWhiteSpace(line) ? "" : line[indentation..]).ToList();
    }

    /// <summary>A tag with everything written behind it, up to the next tag or an empty line.</summary>
    private sealed record Tag(string Name, List<string> Lines)
    {
        /// <summary>The name in the spelling the tag is known by.</summary>
        public string Key => Name.ToLowerInvariant() switch
        {
            "returns" => "return",
            "throw" => "throws",
            var name => name,
        };

        public string Text => string.Join('\n', Trimmed([Lines[0], .. Dedented(Lines.Skip(1).ToList())]));
    }

    private static readonly HashSet<string> TagsWithoutText = ["async", "nodiscard", "private", "protected", "public", "package"];

    /// <summary>
    /// Parses the lines of a comment whose markers are already stripped.
    /// </summary>
    public static DocComment Parse(IReadOnlyList<string> lines, IReadOnlySet<string>? knownTypes = null)
    {
        var types = knownTypes ?? NoTypes;
        var (text, tags) = Separate(lines);
        var paragraphs = Trimmed(Dedented(text));
        var summaryLength = LengthOfFirstParagraph(paragraphs);

        var byName = tags.ToLookup(tag => tag.Key, tag => tag.Text);

        return new DocComment
        {
            Lines = lines,
            Summary = string.Join('\n', paragraphs.Take(summaryLength)),
            Remarks = string.Join('\n', Trimmed(paragraphs.Skip(summaryLength))),
            Params = byName["param"].Select(tag => ParseParam(tag, types)).ToList(),
            Fields = byName["field"].Select(tag => ParseParam(FieldVisibility().Replace(tag, ""), types)).ToList(),
            Returns = byName["return"].Select(tag => ParseReturn(tag, types)).ToList(),
            Throws = byName["throws"].Where(HasText).ToList(),
            See = byName["see"].Where(HasText).ToList(),
            Examples = byName["example"].Where(HasText).ToList(),
            Overloads = byName["overload"].Where(HasText).Select(tag => new DocOverload(tag)).ToList(),
            Generics = byName["generic"].SelectMany(tag => ParseGenerics(tag, types)).ToList(),
            Deprecated = byName.Contains("deprecated"),
            DeprecatedReason = byName["deprecated"].LastOrDefault(HasText),
            Async = byName.Contains("async"),
            NoDiscard = byName.Contains("nodiscard"),
            Since = byName["since"].LastOrDefault(HasText),
            Visibility = tags.Select(tag => VisibilityOf(tag.Key)).LastOrDefault(visibility => visibility != DocVisibility.Default),
            Custom = tags.Where(tag => !KnownTags.Contains(tag.Key))
                .GroupBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Select(tag => tag.Text).ToList(), StringComparer.OrdinalIgnoreCase),
        };
    }

    private static readonly HashSet<string> KnownTags =
    [
        "param", "field", "return", "throws", "see", "example", "overload", "generic", "deprecated", "since", .. TagsWithoutText,
    ];

    private static bool HasText(string text) => text.Length > 0;

    private static DocVisibility VisibilityOf(string tag) => tag switch
    {
        "public" => DocVisibility.Public,
        "private" => DocVisibility.Private,
        "protected" => DocVisibility.Protected,
        "package" => DocVisibility.Package,
        _ => DocVisibility.Default,
    };

    /// <summary>
    /// Separates the free text of a comment from its tags. The text of a tag goes on until an
    /// empty line, that of an example until the next tag. Nothing inside a code fence is a tag.
    /// </summary>
    private static (List<string> Text, List<Tag> Tags) Separate(IReadOnlyList<string> lines)
    {
        var text = new List<string>();
        var tags = new List<Tag>();
        Tag? open = null;
        var isFenced = false;

        foreach (var line in lines)
        {
            if (!isFenced && TagLine().Match(line) is { Success: true } match)
            {
                var tag = new Tag(match.Groups["name"].Value, [match.Groups["text"].Value]);
                tags.Add(tag);
                open = TagsWithoutText.Contains(tag.Key) ? null : tag;
                continue;
            }

            if (MarkdownHtml.IsFence(line)) isFenced = !isFenced;
            if (string.IsNullOrWhiteSpace(line) && !isFenced && open?.Key != "example") open = null;
            (open?.Lines ?? text).Add(line);
        }

        return (text, tags);
    }

    [GeneratedRegex(@"^\s*@(?<name>[A-Za-z][\w.-]*)(?:\s+(?<text>.*))?$")]
    private static partial Regex TagLine();

    [GeneratedRegex(@"^(?:private|protected|public|package)\s+(?=\S+\s)")]
    private static partial Regex FieldVisibility();

    private static int LengthOfFirstParagraph(IReadOnlyList<string> lines)
    {
        var isFenced = false;
        for (var index = 0; index < lines.Count; index++)
        {
            if (MarkdownHtml.IsFence(lines[index])) isFenced = !isFenced;
            if (!isFenced && lines[index].Length == 0) return index;
        }

        return lines.Count;
    }

    private static DocParam ParseParam(string text, IReadOnlySet<string> knownTypes)
    {
        var (name, rest) = SplitWord(text);
        var isOptional = name.EndsWith('?');
        var (type, description) = DocTypeText.Split(rest, knownTypes);
        return new DocParam(isOptional ? name[..^1] : name, isOptional, type, WithoutSeparator(description));
    }

    /// <summary>
    /// Parses <c>@return description</c>, <c>@return type description</c> and the LuaCATS form
    /// <c>@return type name #description</c>.
    /// </summary>
    private static DocReturn ParseReturn(string text, IReadOnlySet<string> knownTypes)
    {
        var (type, rest) = DocTypeText.Split(text, knownTypes);
        return NamedReturn().Match(rest) is { Success: true } named
            ? new DocReturn(named.Groups["name"].Value, type, named.Groups["description"].Value)
            : new DocReturn(null, type, WithoutSeparator(rest));
    }

    [GeneratedRegex(@"^(?<name>[A-Za-z_]\w*)\s+#\s*(?<description>.*)$", RegexOptions.Singleline)]
    private static partial Regex NamedReturn();

    /// <summary>The description without the <c>-</c> or <c>#</c> that sets it apart from the type.</summary>
    private static string WithoutSeparator(string text)
    {
        return text.StartsWith('#') || text.StartsWith("- ") ? text[1..].TrimStart() : text;
    }

    /// <summary>
    /// Parses <c>@generic T description</c> and the LuaCATS form <c>@generic K: string, V</c>.
    /// </summary>
    private static IEnumerable<DocGeneric> ParseGenerics(string text, IReadOnlySet<string> knownTypes)
    {
        while (GenericName().Match(text) is { Success: true } match)
        {
            var rest = text[match.Length..].TrimStart();
            string? bound = null;
            if (rest.StartsWith(':'))
            {
                (bound, var behind) = DocTypeText.Split(rest[1..].TrimStart(), knownTypes);
                if (bound == null) (bound, behind) = SplitWord(rest[1..].TrimStart());
                if (bound.EndsWith(',')) (bound, behind) = (bound[..^1], "," + behind);
                rest = behind;
            }

            var hasNext = rest.StartsWith(',');
            yield return new DocGeneric(match.Groups["name"].Value, bound, hasNext ? "" : WithoutSeparator(rest));
            if (!hasNext) yield break;
            text = rest[1..].TrimStart();
        }
    }

    [GeneratedRegex(@"^(?<name>[A-Za-z_]\w*)")]
    private static partial Regex GenericName();

    private static (string Word, string Remainder) SplitWord(string text)
    {
        var end = 0;
        while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
        return (text[..end], text[end..].TrimStart());
    }
}
