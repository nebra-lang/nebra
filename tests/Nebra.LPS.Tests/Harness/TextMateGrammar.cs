using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace Nebra.LPS.Tests.Harness;

/// <summary>A piece of a line with the scopes a TextMate grammar gives it, the innermost last.</summary>
internal sealed record ScopedText(string Text, int Line, int Column, IReadOnlyList<string> Scopes)
{
    public bool Has(string scope) => Scopes.Any(candidate => candidate == scope || candidate.StartsWith(scope + '.', StringComparison.Ordinal));
}

/// <summary>
/// Splits a text the way an editor does with a TextMate grammar: line by line, always taking the
/// rule that matches first, and of several at one place the one written first. Covers the parts
/// of the format the grammar of the extension uses.
/// </summary>
internal sealed class TextMateGrammar(JObject grammar)
{
    private readonly Dictionary<string, Regex> _patterns = [];

    private sealed record Open(JToken Rule, string? End, IReadOnlyList<string> Scopes);

    public List<ScopedText> Tokenize(string text)
    {
        var tokens = new List<ScopedText>();
        var open = new Stack<Open>([new Open(grammar, null, [])]);
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        for (var index = 0; index < lines.Length; index++) TokenizeLine(lines[index] + '\n', index + 1, open, tokens);
        return tokens;
    }

    private void TokenizeLine(string line, int number, Stack<Open> open, List<ScopedText> tokens)
    {
        var position = 0;
        while (Next(line, position, open.Peek()) is var (rule, match) && match != null)
        {
            Add(position, match.Index, open.Peek().Scopes);
            if (rule == null)
            {
                var ended = open.Pop();
                AddCaptures(match, ended.Rule["endCaptures"], [.. open.Peek().Scopes, .. Named(ended.Rule, "name")]);
            }
            else if (rule["begin"] != null)
            {
                IReadOnlyList<string> scopes = [.. open.Peek().Scopes, .. Named(rule, "name")];
                AddCaptures(match, rule["beginCaptures"], scopes);
                open.Push(new Open(rule, EndOf(rule, match), [.. scopes, .. Named(rule, "contentName")]));
            }
            else
            {
                AddCaptures(match, rule["captures"], [.. open.Peek().Scopes, .. Named(rule, "name")]);
            }

            position = match.Index + match.Length;
        }

        Add(position, line.Length, open.Peek().Scopes);

        void Add(int start, int end, IReadOnlyList<string> scopes)
        {
            if (line[start..end].Trim().Length > 0) tokens.Add(new ScopedText(line[start..end], number, start, scopes));
        }

        void AddCaptures(Match match, JToken? captures, IReadOnlyList<string> scopes)
        {
            var start = match.Index;
            foreach (var group in match.Groups.Values.Where(group => group.Success && captures?[group.Name] != null).OrderBy(group => group.Index))
            {
                Add(start, group.Index, scopes);
                Add(group.Index, group.Index + group.Length, [.. scopes, .. Named(captures![group.Name]!, "name")]);
                start = group.Index + group.Length;
            }

            Add(start, match.Index + match.Length, scopes);
        }
    }

    private (JToken? Rule, Match? Match) Next(string line, int position, Open open)
    {
        (JToken? Rule, Match? Match) first = (null, null);
        if (open.End != null) Consider(null, open.End);
        foreach (var rule in RulesOf(open.Rule)) Consider(rule, (string)(rule["match"] ?? rule["begin"])!);
        return first;

        void Consider(JToken? rule, string pattern)
        {
            var match = Pattern(pattern).Match(line, position);
            if (match.Success && (first.Match == null || match.Index < first.Match.Index)) first = (rule, match);
        }
    }

    private IEnumerable<JToken> RulesOf(JToken parent)
    {
        foreach (var rule in parent["patterns"] ?? new JArray())
        {
            var included = (string?)rule["include"] switch
            {
                null => rule,
                "$self" => grammar,
                var name => grammar["repository"]![name[1..]] ?? throw new KeyNotFoundException($"The grammar has no rule '{name}'.")
            };
            if (included["match"] != null || included["begin"] != null) yield return included;
            else foreach (var nested in RulesOf(included)) yield return nested;
        }
    }

    private Regex Pattern(string pattern)
    {
        return _patterns.TryGetValue(pattern, out var regex) ? regex : _patterns[pattern] = new Regex(pattern, RegexOptions.CultureInvariant);
    }

    private static string EndOf(JToken rule, Match begin)
    {
        return Regex.Replace((string)rule["end"]!, @"\\([1-9])", reference => Regex.Escape(begin.Groups[reference.Groups[1].Value].Value));
    }

    private static string[] Named(JToken rule, string property) => (string?)rule[property] is { } name ? [name] : [];
}
