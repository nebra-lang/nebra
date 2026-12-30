using Nebra.Configuration;

namespace Nebra.Compiler;

/// <summary>
/// Finds the file a program starts with, for <c>nebra run</c> and <c>nebra compile</c> alike: the
/// <c>entry</c> of <c>nebra.toml</c>, a file with one of the usual names, or the only file there is.
/// </summary>
internal static class ProgramEntry
{
    private static readonly string[] UsualNames = ["main", "index", "init"];

    /// <summary>What to do when there is none of the usual names.</summary>
    public static string Advice(Config config)
    {
        return $"Set `entry` in nebra.toml, or add a {string.Join(".neb, ", UsualNames[..^1])}.neb or {UsualNames[^1]}.neb to '{config.Source}'.";
    }

    /// <summary>
    /// The path of the file in <paramref name="outputDirectory"/> the program starts with, or
    /// <c>null</c> when there is none.
    /// </summary>
    /// <param name="configured">The <c>entry</c> of <c>nebra.toml</c>.</param>
    /// <param name="outputDirectory">Where the output is.</param>
    /// <param name="written">
    /// The files the output consists of. The directory may hold others, which earlier builds left:
    /// they are not the program anymore.
    /// </param>
    /// <param name="only">The output of the only source, if there is no more than one.</param>
    public static string? Find(string? configured, string outputDirectory, IReadOnlySet<string> written, string? only)
    {
        if (string.IsNullOrEmpty(configured))
        {
            return UsualNames.Select(name => Path.GetFullPath(Path.Combine(outputDirectory, name + ".lua"))).FirstOrDefault(written.Contains) ?? only;
        }

        var isSource = configured.EndsWith(".neb", StringComparison.OrdinalIgnoreCase);
        var isLua = configured.EndsWith(".lua", StringComparison.OrdinalIgnoreCase);
        var name = isSource || isLua ? Path.ChangeExtension(configured, ".lua") : configured + ".lua";
        var path = Path.GetFullPath(Path.Combine(outputDirectory, name));
        return written.Contains(path) || (!isSource && File.Exists(path)) ? path : null;
    }
}
