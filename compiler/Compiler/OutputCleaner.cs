using Nebra.Configuration;
using Nebra.IR;
using Nebra.LPS;
using Nebra.PackageManager;
using Nebra.Runtime;

namespace Nebra.Compiler;

/// <summary>
/// Removes what earlier builds left in the output directory, so the output of a deleted source
/// file cannot be loaded or shipped. Only a directory that holds nothing else a build needs is touched, and files written
/// since the build started, such as by a pre-build script, stay. So do hidden entries, such as the
/// <c>.git</c> of an output directory that is a checkout of its own, which no build writes.
/// </summary>
public static class OutputCleaner
{
    /// <summary>
    /// Clears the output directory of the project at <paramref name="projectRoot"/> of everything
    /// older than <paramref name="buildStart"/>. Returns why it was left alone, or <c>null</c>.
    /// </summary>
    public static string? Clean(Config config, string projectRoot, DateTime buildStart)
    {
        var output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(projectRoot, config.Output)));
        if (!Directory.Exists(output)) return null;

        var refusal = Refusal(config, projectRoot, output);
        if (refusal != null) return refusal;

        RemoveStale(output, buildStart);
        return null;
    }

    /// <summary>
    /// Deletes what was generated from <paramref name="sources"/>, which are relative to the source
    /// directory, and the directories in <paramref name="output"/> that are empty without it.
    /// </summary>
    public static void RemoveOutputOf(IEnumerable<string> sources, string output)
    {
        foreach (var source in sources)
        {
            var generated = Path.Combine(output, Path.ChangeExtension(source, ".lua"));
            foreach (var path in new[] { generated, generated + ".map" })
            {
                if (File.Exists(path)) File.Delete(path);
            }

            var directory = Path.GetDirectoryName(generated);
            while (directory != null && IsBeneath(directory, output) && Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
                directory = Path.GetDirectoryName(directory);
            }
        }
    }

    /// <summary>
    /// Why <paramref name="output"/> is no directory a build has for itself, or <c>null</c> when it
    /// is one. Links in the paths are followed, so none of them leads to something else.
    /// </summary>
    private static string? Refusal(Config config, string projectRoot, string output)
    {
        if (new DirectoryInfo(output).LinkTarget != null) return "it is a symbolic link";

        var root = DirectoryTree.RealPath(projectRoot);
        var directory = DirectoryTree.RealPath(output);
        if (!SourcePaths.IsInside(directory, root) || SourcePaths.IsInside(root, directory)) return "it is not a subdirectory of the project";

        var names = Path.GetRelativePath(root, directory).Split(Path.DirectorySeparatorChar);
        if (names.Contains(".git", SourcePaths.Comparer)) return "it belongs to git";
        if (names.Contains(InstalledPackages.ModulesDirName, SourcePaths.Comparer)) return "it holds installed packages";
        if (File.Exists(Path.Combine(directory, "nebra.toml"))) return "it contains a nebra.toml";
        if (Directory.Exists(Path.Combine(directory, InstalledPackages.ModulesDirName))) return "it contains installed packages";

        var source = RealPath(root, config.Source);
        if (SourcePaths.IsInside(source, directory)) return "it contains the source directory";
        if (SourcePaths.IsInside(directory, source) && HoldsSources(directory)) return "it contains source files";

        var needed = Needed(config).FirstOrDefault(path => SourcePaths.IsInside(RealPath(root, path), directory));
        if (needed != null) return $"it contains '{needed}', which the project needs";

        var surrounding = config.Assets.Keys.FirstOrDefault(asset => IsInAsset(directory, RealPath(root, asset), root));
        return surrounding != null ? $"it is in the asset directory '{surrounding}'" : null;
    }

    private static string RealPath(string root, string path) => DirectoryTree.RealPath(Path.Combine(root, path));

    private static bool HoldsSources(string directory)
    {
        return ProjectFiles.Files(directory, "*.neb").Any(file => !PreparsedFile.IsDeclarationPath(file));
    }

    /// <summary>What a build or a test run reads besides the sources.</summary>
    private static IEnumerable<string> Needed(Config config)
    {
        return [.. config.Assets.Keys, .. config.Annotations, .. config.Globals, .. config.Code.Libs, .. config.Extends, .. config.Test.Dirs];
    }

    /// <summary>
    /// Whether <paramref name="directory"/> is a part of an asset. A project that has itself or its
    /// surroundings as an asset leaves out its output, which is a directory of its own then.
    /// </summary>
    private static bool IsInAsset(string directory, string asset, string root)
    {
        return SourcePaths.IsInside(directory, asset) && !SourcePaths.IsInside(root, asset);
    }

    private static bool IsBeneath(string path, string directory)
    {
        var prefix = directory.EndsWith(Path.DirectorySeparatorChar) ? directory : directory + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static void RemoveStale(string directory, DateTime buildStart)
    {
        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            if (!entry.Name.StartsWith('.')) RemoveEntry(entry, buildStart);
        }
    }

    private static void RemoveEntry(FileSystemInfo entry, DateTime buildStart)
    {
        if (entry is DirectoryInfo directory && entry.LinkTarget == null)
        {
            RemoveStale(directory.FullName, buildStart);
            if (!directory.EnumerateFileSystemInfos().Any()) directory.Delete();
            return;
        }

        if (entry.LastWriteTimeUtc < buildStart) entry.Delete();
    }
}
