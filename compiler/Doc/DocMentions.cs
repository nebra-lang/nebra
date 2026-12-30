using System.Text.RegularExpressions;

namespace Nebra.Doc;

/// <summary>What a name in a tag of a documentation comment stands for.</summary>
public enum DocMentionKind
{
    Parameter,
    TypeParameter,
    Field,
    Type
}

/// <summary>A name written in a tag of a documentation comment, at a 1-based line and column.</summary>
public readonly record struct DocMention(DocMentionKind Kind, string Name, int Line, int Column);

public static partial class DocCommentParser
{
    /// <summary>
    /// The names in the tags of the comment above <paramref name="targetLine"/>: those of the
    /// parameters, type parameters and fields they describe, and those in the types they give them.
    /// </summary>
    public static IEnumerable<DocMention> MentionsAbove(string[] lines, int targetLine, IReadOnlySet<string> knownTypes)
    {
        if (targetLine <= 1 || targetLine > lines.Length + 1) yield break;

        var last = SkipAnnotations(lines, targetLine - 2);
        var isFenced = false;
        for (var index = FirstLineOfComment(lines, last); index <= last; index++)
        {
            var line = lines[index].TrimEnd();
            var content = line[Marker().Match(line).Length..];
            if (MarkdownHtml.IsFence(content)) isFenced = !isFenced;
            if (isFenced || TagLine().Match(content) is not { Success: true } tag) continue;

            var text = tag.Groups["text"].Value;
            foreach (var (kind, name, start) in MentionsIn(new Tag(tag.Groups["name"].Value, [text]).Key, text, knownTypes))
            {
                yield return new DocMention(kind, name, index + 1, line.Length - content.Length + tag.Groups["text"].Index + start + 1);
            }
        }
    }

    /// <summary>The index of the first line of the comment that ends in the line <paramref name="last"/>, or one behind it when there is none.</summary>
    private static int FirstLineOfComment(string[] lines, int last)
    {
        if (CollectLineDoc(lines, last) is { } collected) return last - collected.Count + 1;
        return CollectBlockDoc(lines, last) == null ? last + 1 : Array.FindLastIndex(lines, last, line => line.Contains("--[[", StringComparison.Ordinal));
    }

    private static IEnumerable<(DocMentionKind Kind, string Name, int Start)> MentionsIn(string tag, string text, IReadOnlySet<string> knownTypes)
    {
        switch (tag)
        {
            case "param" or "field":
                var visibility = tag == "field" ? FieldVisibility().Match(text).Length : 0;
                var (name, rest) = SplitWord(text[visibility..]);
                return [(tag == "param" ? DocMentionKind.Parameter : DocMentionKind.Field, name.TrimEnd('?'), visibility), .. TypesIn(DocTypeText.Split(rest, knownTypes).Type, text.Length - rest.Length)];
            case "return":
                return TypesIn(DocTypeText.Split(text, knownTypes).Type, 0);
            case "generic":
                return TypeParametersIn(text, knownTypes);
            default:
                return [];
        }
    }

    private static IEnumerable<(DocMentionKind Kind, string Name, int Start)> TypeParametersIn(string text, IReadOnlySet<string> knownTypes)
    {
        var rest = text;
        while (GenericName().Match(rest) is { Success: true } match)
        {
            yield return (DocMentionKind.TypeParameter, match.Value, text.Length - rest.Length);

            rest = rest[match.Length..].TrimStart();
            if (rest.StartsWith(':'))
            {
                var bound = rest[1..].TrimStart();
                (var type, rest) = DocTypeText.Split(bound, knownTypes);
                foreach (var mention in TypesIn(type, text.Length - bound.Length)) yield return mention;
                if (type == null) rest = bound[SplitWord(bound).Word.TrimEnd(',').Length..].TrimStart();
            }

            if (!rest.StartsWith(',')) yield break;
            rest = rest[1..].TrimStart();
        }
    }

    private static IEnumerable<(DocMentionKind Kind, string Name, int Start)> TypesIn(string? type, int start)
    {
        return type == null ? [] : TypeName().Matches(type).Select(match => (DocMentionKind.Type, match.Value, start + match.Index));
    }

    [GeneratedRegex(@"^\s*(?:---|--\[\[|\*|--)?")]
    private static partial Regex Marker();

    [GeneratedRegex(@"[A-Za-z_]\w*")]
    private static partial Regex TypeName();
}
