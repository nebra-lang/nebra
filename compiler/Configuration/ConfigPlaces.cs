using Nebra.Diagnostics;

namespace Nebra.Configuration;

/// <summary>Finds where a setting is written, for what is wrong about it only a build can tell.</summary>
internal static class ConfigPlaces
{
    /// <summary>
    /// The place of <paramref name="key"/> in the <c>nebra.toml</c> of the project, or in the file it
    /// extends that sets it. A setting that is written nowhere is at the start of the <c>nebra.toml</c>.
    /// </summary>
    public static TextSpan Of(Config config, params string[] key)
    {
        foreach (var file in config.Files)
        {
            if (Written(file, key) is { } place) return place;
        }

        return new TextSpan(config.Files.FirstOrDefault() ?? Path.Combine(config.ProjectRoot, "nebra.toml"), 1, 1, 1, 1);
    }

    private static TextSpan? Written(string file, string[] key)
    {
        try
        {
            var syntax = ConfigSyntax.Parse(file, File.ReadAllText(file));
            if (syntax.Keys.LastOrDefault(candidate => candidate.Path.SequenceEqual(key)) is not { Span: var span }) return null;

            return new TextSpan(file, span.Start.Line + 1, span.Start.Column + 1, span.End.Line + 1, span.End.Column + 2);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ConfigException)
        {
            return null;
        }
    }
}
