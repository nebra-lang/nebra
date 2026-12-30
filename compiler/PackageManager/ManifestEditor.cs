using Nebra.Configuration;
using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace Nebra.PackageManager;

/// <summary>
/// Adds and removes dependencies in the text of a <c>nebra.toml</c>. Only the entry itself is
/// touched, so formatting and comments stay as the user wrote them, and entries are recognized in
/// every form TOML offers: a table, an inline table, dotted keys and a table per dependency.
/// </summary>
internal static class ManifestEditor
{
    /// <summary>
    /// One place where a dependency is declared. <see cref="Value"/> is <c>null</c> when it is
    /// spread over several keys, and <see cref="Start"/> to <see cref="End"/> is what removing it takes out.
    /// </summary>
    private sealed record Entry(string Name, int Start, int End, SourceSpan? Value);

    public static string GroupTableName(DependencyGroup group) => group switch
    {
        DependencyGroup.Dev => "dev_dependencies",
        DependencyGroup.Peer => "peer_dependencies",
        _ => "dependencies",
    };

    /// <summary>Returns <paramref name="manifest"/> with <paramref name="name"/> set to <paramref name="specifier"/> in the table of <paramref name="group"/>.</summary>
    public static string AddOrUpdate(string manifest, DependencyGroup group, string name, string specifier)
    {
        var table = GroupTableName(group);
        var value = TomlText.Quote(specifier);
        var entries = EntriesOf(manifest, Parse(manifest), table).Where(entry => entry.Name == name).ToList();
        if (entries is [{ Value: { } span }])
            return Checked(manifest[..span.Start.Offset] + value + manifest[(span.End.Offset + 1)..]);

        var remaining = Without(manifest, entries);
        return Checked(WithNewEntry(remaining, Parse(remaining), table, $"{TomlText.Key(name)} = {value}"));
    }

    /// <summary>Returns <paramref name="manifest"/> without the dependency <paramref name="name"/>, or <c>null</c> when no table of <paramref name="groups"/> has it.</summary>
    public static string? Remove(string manifest, string name, params DependencyGroup[] groups)
    {
        var document = Parse(manifest);
        var entries = groups
            .SelectMany(group => EntriesOf(manifest, document, GroupTableName(group)))
            .Where(entry => entry.Name == name)
            .ToList();
        return entries.Count == 0 ? null : Checked(Without(manifest, entries));
    }

    private static DocumentSyntax Parse(string manifest)
    {
        var document = SyntaxParser.Parse(manifest, "nebra.toml", validate: false);
        return document.HasErrors
            ? throw new PackageManagerException($"nebra.toml is not valid: {document.Diagnostics.First()}")
            : document;
    }

    private static string Checked(string manifest)
    {
        return SyntaxParser.Parse(manifest, "nebra.toml", validate: true).HasErrors
            ? throw new PackageManagerException("nebra.toml cannot be changed automatically the way it is written; edit the dependency by hand")
            : manifest;
    }

    private static string Without(string manifest, IEnumerable<Entry> entries)
    {
        foreach (var entry in entries.OrderByDescending(entry => entry.Start))
        {
            manifest = manifest.Remove(entry.Start, entry.End - entry.Start);
        }

        return manifest;
    }

    private static IEnumerable<Entry> EntriesOf(string manifest, DocumentSyntax document, string table)
    {
        foreach (var pair in document.KeyValues)
        {
            var key = TomlText.PartsOf(pair.Key);
            if (key[0] != table) continue;

            if (key.Count > 1)
            {
                yield return new Entry(key[1], LineStart(manifest, pair), LineEnd(manifest, pair), key.Count == 2 ? pair.Value?.Span : null);
            }
            else if (pair.Value is InlineTableSyntax inline)
            {
                foreach (var entry in EntriesOf(inline)) yield return entry;
            }
        }

        foreach (var section in document.Tables.OfType<TableSyntax>())
        {
            var name = TomlText.PartsOf(section.Name);
            if (name[0] != table) continue;

            if (name.Count > 1)
            {
                yield return new Entry(name[1], LineStart(manifest, section), LineEnd(manifest, section), null);
                continue;
            }

            foreach (var pair in section.Items)
            {
                var key = TomlText.PartsOf(pair.Key);
                yield return new Entry(key[0], LineStart(manifest, pair), LineEnd(manifest, pair), key.Count == 1 ? pair.Value?.Span : null);
            }
        }
    }

    private static IEnumerable<Entry> EntriesOf(InlineTableSyntax inline)
    {
        var pairs = inline.Items.Select(item => item.KeyValue!).ToList();
        for (var index = 0; index < pairs.Count; index++)
        {
            var key = TomlText.PartsOf(pairs[index].Key);
            var start = index > 0 ? EndOf(pairs[index - 1]) : pairs[index].Span.Start.Offset;
            var end = index > 0 || pairs.Count == 1 ? EndOf(pairs[index]) : pairs[index + 1].Span.Start.Offset;
            yield return new Entry(key[0], start, end, key.Count == 1 ? pairs[index].Value?.Span : null);
        }
    }

    /// <summary>
    /// Adds <paramref name="entry"/> where the dependencies of <paramref name="table"/> are
    /// declared already, or in a new table at the end.
    /// </summary>
    private static string WithNewEntry(string manifest, DocumentSyntax document, string table, string entry)
    {
        var newLine = manifest.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        var section = document.Tables.OfType<TableSyntax>().FirstOrDefault(candidate => TomlText.PartsOf(candidate.Name) is [var name] && name == table);
        if (section != null)
        {
            var previous = (SyntaxNode?)section.Items.LastOrDefault() ?? section.CloseBracket!;
            return WithLineAfter(manifest, previous, entry, newLine);
        }

        var pairs = document.KeyValues.Where(pair => TomlText.PartsOf(pair.Key)[0] == table).ToList();
        if (pairs is [{ Value: InlineTableSyntax inline }])
        {
            var last = inline.Items.LastOrDefault()?.KeyValue;
            return last != null
                ? manifest.Insert(EndOf(last), $", {entry}")
                : manifest.Insert(inline.OpenBrace!.Span.End.Offset + 1, $" {entry} ");
        }

        if (pairs.Count > 0) return WithLineAfter(manifest, pairs[^1], $"{table}.{entry}", newLine);

        var separator = manifest.Length == 0 ? "" : manifest.EndsWith('\n') ? newLine : newLine + newLine;
        return $"{manifest}{separator}[{table}]{newLine}{entry}{newLine}";
    }

    private static string WithLineAfter(string manifest, SyntaxNode node, string line, string newLine)
    {
        var end = LineEnd(manifest, node);
        var isTerminated = end > 0 && manifest[end - 1] == '\n';
        return manifest.Insert(end, isTerminated ? line + newLine : newLine + line);
    }

    /// <summary>The offset after the text of <paramref name="node"/>.</summary>
    private static int EndOf(SyntaxNode node)
    {
        return node.Span.End.Offset + 1;
    }

    private static int LineStart(string manifest, SyntaxNode node)
    {
        var start = node.Span.Start.Offset;
        return start == 0 ? 0 : manifest.LastIndexOf('\n', start - 1) + 1;
    }

    /// <summary>The offset after the line <paramref name="node"/> ends in, its line break included.</summary>
    private static int LineEnd(string manifest, SyntaxNode node)
    {
        var lineBreak = manifest.IndexOf('\n', node.Span.End.Offset);
        return lineBreak < 0 ? manifest.Length : lineBreak + 1;
    }
}
