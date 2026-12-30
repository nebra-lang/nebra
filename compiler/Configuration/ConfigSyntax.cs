using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace Nebra.Configuration;

/// <summary>One key a configuration file sets, as the path of sections leading to it.</summary>
internal sealed record ConfigKey(IReadOnlyList<string> Path, SourceSpan Span, bool IsSection)
{
    /// <summary>The place of the key, the way messages about TOML name it.</summary>
    public string Position => $"({Span.Start.Line + 1},{Span.Start.Column + 1})";

    /// <summary>Whether it is a section written with two brackets, <c>[[name]]</c>, which is an entry of a list.</summary>
    public bool IsEntry { get; init; }
}

/// <summary>The keys of a configuration file with the places they are written at.</summary>
internal sealed class ConfigSyntax
{
    private ConfigSyntax(List<ConfigKey> keys)
    {
        Keys = keys;
    }

    /// <summary>Every section and every key, in the order of the file.</summary>
    public IReadOnlyList<ConfigKey> Keys { get; }

    /// <summary>Reads the keys of <paramref name="text"/>. Throws a <see cref="ConfigException"/> when it is no valid TOML.</summary>
    public static ConfigSyntax Parse(string file, string text)
    {
        var document = SyntaxParser.Parse(text, file, validate: true);
        if (document.HasErrors)
        {
            var problem = document.Diagnostics.First(diagnostic => diagnostic.Kind == DiagnosticMessageKind.Error);
            throw new ConfigException(file, $"({problem.Span.Start.Line + 1},{problem.Span.Start.Column + 1}): {problem.Message}");
        }

        var keys = new List<ConfigKey>();
        Collect(document.KeyValues, [], keys);
        foreach (var table in document.Tables)
        {
            var path = TomlText.PartsOf(table.Name);
            keys.Add(new ConfigKey(path, table.Name!.Span, IsSection: true) { IsEntry = table is TableArraySyntax });
            Collect(table.Items, path, keys);
        }

        return new ConfigSyntax(keys);
    }

    private static void Collect(IEnumerable<KeyValueSyntax> pairs, List<string> section, List<ConfigKey> keys)
    {
        foreach (var pair in pairs)
        {
            List<string> path = [.. section, .. TomlText.PartsOf(pair.Key)];
            keys.Add(new ConfigKey(path, pair.Key!.Span, IsSection: false));
            if (pair.Value is InlineTableSyntax table) Collect(table.Items.Select(item => item.KeyValue!), path, keys);
        }
    }

    /// <summary>The place <paramref name="path"/> is set at, or the start of the file when it is not.</summary>
    public string PositionOf(params string[] path)
    {
        return Keys.LastOrDefault(key => key.Path.SequenceEqual(path))?.Position ?? "(1,1)";
    }
}
