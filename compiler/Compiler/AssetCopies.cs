using Nebra.Configuration;

namespace Nebra.Compiler;

/// <summary>
/// The files <c>[assets]</c> copies into the output. Where the output lies among the sources, as in a
/// project with <c>source = "."</c>, a copied <c>.neb</c> file is no source of the next build.
/// </summary>
internal static class AssetCopies
{
    /// <summary>
    /// Whether <paramref name="file"/> is a copy an asset of the project in <paramref name="projectRoot"/>
    /// put into the output: a build recorded it, or it equals the original. Another file at the target
    /// of an asset is one the asset would replace.
    /// </summary>
    public static bool Include(Config config, string projectRoot, string file)
    {
        if (config.Assets.Count == 0) return false;

        var output = Path.GetFullPath(Path.Combine(projectRoot, config.Output));
        if (!SourcePaths.IsInside(file, output)) return false;

        return config.Assets
            .Select(asset => OriginalOf(file, Path.GetFullPath(Path.Combine(projectRoot, asset.Key)), Path.Combine(output, asset.Value)))
            .Any(original => original != null && !SourcePaths.IsSame(original, file) && File.Exists(original) && (HaveSameContent(original, file) || BuildRecord.Of(projectRoot).HoldsFile(Path.GetFullPath(file))));
    }

    private static bool HaveSameContent(string left, string right)
    {
        try
        {
            return new FileInfo(left).Length == new FileInfo(right).Length && File.ReadAllBytes(left).AsSpan().SequenceEqual(File.ReadAllBytes(right));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>What <paramref name="file"/> is copied from when the asset <paramref name="source"/> goes to <paramref name="target"/>, or <c>null</c>.</summary>
    private static string? OriginalOf(string file, string source, string target)
    {
        if (Directory.Exists(source)) return SourcePaths.IsInside(file, target) ? Path.Combine(source, Path.GetRelativePath(Path.GetFullPath(target), file)) : null;

        var destination = IsDirectoryTarget(target) ? Path.Combine(target, Path.GetFileName(source)) : target;
        return SourcePaths.IsSame(file, destination) ? source : null;
    }

    /// <summary>Whether a file with the target <paramref name="target"/> is put into it under its own name.</summary>
    public static bool IsDirectoryTarget(string target)
    {
        return Path.EndsInDirectorySeparator(target) || target.Length == 0 || Path.GetFileName(target) is "." or "..";
    }
}
