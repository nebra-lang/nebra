using Nebra.Configuration;
using Nebra.IR;
using Nebra.LPS;
using Nebra.PackageManager;
using Nebra.Runtime;

namespace Nebra.Compiler;

/// <summary>
/// Removes what earlier builds left in the output directory, so the output of a deleted source
/// file cannot be loaded or shipped. Only files the <see cref="BuildRecord"/> of the project knows
/// are touched, as long as they are what a build wrote: whatever else lies there belongs to
/// somebody. So do files written since the build started, such as by a pre-build script. A
/// directory that holds something the project needs is left alone altogether.
/// </summary>
public sealed class OutputCleaner
{
    private const int ShownFiles = 3;

    private readonly Config _config;
    private readonly BuildRecord _record;
    private readonly DateTime _buildStart;
    private readonly string _output;
    private readonly string _realOutput;
    private readonly string? _refusal;

    /// <summary>
    /// Prepares to clean the output directory of the project at <paramref name="projectRoot"/>, of
    /// what <paramref name="record"/> knows and is older than <paramref name="buildStart"/>.
    /// </summary>
    public OutputCleaner(Config config, string projectRoot, BuildRecord record, DateTime buildStart)
    {
        _config = config;
        _record = record;
        _buildStart = buildStart;
        _output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(projectRoot, config.Output)));
        _realOutput = DirectoryTree.RealPath(_output);
        _refusal = Directory.Exists(_output) ? Refusal(config, projectRoot, _output) : null;
    }

    /// <summary>
    /// Whether <see cref="Clean"/> removes the file or directory at <paramref name="path"/> with
    /// everything in it, unless the build writes to it.
    /// </summary>
    public bool Removes(string path)
    {
        if (_refusal != null) return false;
        if (!Directory.Exists(path)) return IsLeftover(path);
        if (new DirectoryInfo(path).LinkTarget != null) return false;

        var entries = Directory.GetFileSystemEntries(path);
        return entries.Length == 0 ? _record.HoldsDirectory(path) : entries.All(Removes);
    }

    /// <summary>
    /// Removes what earlier builds wrote and this one, which writes <paramref name="files"/>, does
    /// not. Returns what the user has to know about files that stay, or <c>null</c>.
    /// </summary>
    public string? Clean(HashSet<string> files)
    {
        var unknown = _refusal != null || _record.HoldsDirectory(_output) ? [] : UnknownFiles(files);
        _record.Add([], [_output]);

        var entries = _record.EntriesIn(_output).ToList();
        var leftovers = entries.Where(path => !IsWrittenAs(path, files) && IsLeftover(path)).ToList();
        if (_refusal != null)
        {
            return leftovers.Count == 0 ? null : $"not clearing the output directory '{_config.Output}': {_refusal}. {Named(leftovers)} of earlier builds stayed there";
        }

        foreach (var file in leftovers) Delete(file, _output);
        foreach (var directory in entries.Where(_record.HoldsDirectory).OrderByDescending(path => path.Length)) DeleteWhenEmpty(directory, _output);

        return unknown.Count == 0 ? null : $"the output directory '{_config.Output}' holds files that no known build of this project wrote, so they stay: {Named(unknown)}. Delete what an older version of Nebra left there";
    }

    /// <summary>
    /// Deletes what was generated from <paramref name="sources"/>, which are relative to the source
    /// directory, as far as <paramref name="record"/> knows it, and the directories in
    /// <paramref name="output"/> that are empty without it.
    /// </summary>
    public static void RemoveOutputOf(IEnumerable<string> sources, string output, BuildRecord record)
    {
        output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(output));
        foreach (var source in sources)
        {
            var generated = Path.GetFullPath(Path.Combine(output, Path.ChangeExtension(source, ".lua")));
            foreach (var path in new[] { generated, generated + ".map" })
            {
                if (record.HoldsFile(path)) Delete(path, output);
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="path"/> is one of <paramref name="files"/> by exactly that name. One
    /// that only differs in case is removed first, or it would keep its former name.
    /// </summary>
    private static bool IsWrittenAs(string path, HashSet<string> files) => files.TryGetValue(path, out var current) && current == path;

    private List<string> UnknownFiles(HashSet<string> files)
    {
        return ProjectFiles.Files(_output, "*")
            .Where(path => !Path.GetFileName(path).StartsWith('.') && !files.Contains(path) && !_record.HoldsFile(path) && File.GetLastWriteTimeUtc(path) < _buildStart)
            .ToList();
    }

    private bool IsLeftover(string path)
    {
        return _record.HoldsFile(path) && File.GetLastWriteTimeUtc(path) < _buildStart && SourcePaths.IsInside(DirectoryTree.RealPath(path), _realOutput);
    }

    private string Named(List<string> files)
    {
        var shown = files.Order(StringComparer.Ordinal).Take(ShownFiles).Select(file => $"'{Path.GetRelativePath(_output, file).Replace(Path.DirectorySeparatorChar, '/')}'");
        return string.Join(", ", shown) + (files.Count > ShownFiles ? $" and {files.Count - ShownFiles} more" : "");
    }

    private static void Delete(string file, string output)
    {
        File.Delete(file);
        DeleteWhenEmpty(Path.GetDirectoryName(file)!, output);
    }

    /// <summary>Deletes <paramref name="directory"/> and those above it up to <paramref name="output"/>, as long as they are empty.</summary>
    private static void DeleteWhenEmpty(string directory, string output)
    {
        while (IsBeneath(directory, output) && Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
        {
            Directory.Delete(directory);
            directory = Path.GetDirectoryName(directory)!;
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
        return SourcePaths.IsInside(path, directory) && !SourcePaths.Comparer.Equals(path, directory);
    }
}
