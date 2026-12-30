using Nebra.Compiler.Passes;
using Nebra.IR;
using Nebra.PackageManager;

namespace Nebra.Compiler;

/// <summary>Comparing and naming the files of a project, by the rules of the file system they lie in.</summary>
public static class SourcePaths
{
    /// <summary>Compares paths: Linux tells <c>Player.neb</c> and <c>player.neb</c> apart, Windows and macOS do not.</summary>
    public static StringComparer Comparer { get; } = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <inheritdoc cref="Comparer"/>
    public static StringComparison Comparison { get; } = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>Whether <paramref name="module"/>, the module of an import as written, can name a file. No path holds a NUL.</summary>
    public static bool CanNameFile(string module) => !module.Contains('\0');

    /// <summary><paramref name="name"/> as the name of a file: what no name of a file can hold on some system becomes a <c>-</c>, and one of dots alone gives <c>_</c>.</summary>
    public static string FileNameOf(string name)
    {
        if (name.Trim('.').Length == 0) return "_";

        return string.Concat(name.Select(character => char.IsControl(character) || "<>:\"|?*\\".Contains(character) ? '-' : character));
    }

    /// <summary>Whether two paths name the same file or directory, however they are written.</summary>
    public static bool IsSame(string left, string right) => Comparer.Equals(Normalized(left), Normalized(right));

    /// <summary>Whether <paramref name="path"/> is <paramref name="directory"/> itself or lies below it.</summary>
    public static bool IsInside(string path, string directory)
    {
        var full = Normalized(path);
        var root = Normalized(directory);
        if (full.Equals(root, Comparison)) return true;

        return full.StartsWith(root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar, Comparison);
    }

    private static string Normalized(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>The deepest directory all of <paramref name="files"/> lie in, or the working directory when there is none.</summary>
    public static string CommonDirectory(IEnumerable<string> files)
    {
        string? common = null;
        foreach (var directory in files.Select(file => Path.GetDirectoryName(Path.GetFullPath(file)) ?? ""))
        {
            common ??= directory;
            while (common.Length > 0 && !IsInside(directory, common)) common = Path.GetDirectoryName(common) ?? "";
        }

        return string.IsNullOrEmpty(common) ? Environment.CurrentDirectory : common;
    }

    /// <summary>
    /// The name of the module in <paramref name="file"/> as seen from <paramref name="directory"/>:
    /// its path below the directory with forward slashes and without the extension. <c>null</c> for
    /// a file outside of the directory or one of a package installed there.
    /// </summary>
    public static string? ModuleBelow(string directory, string file)
    {
        if (!IsInside(file, directory)) return null;

        var relative = Path.GetRelativePath(Path.GetFullPath(directory), Path.GetFullPath(file)).Replace('\\', '/');
        return IsInstalled(relative) ? null : WithoutExtension(relative);
    }

    /// <summary>
    /// Whether <paramref name="file"/> belongs to the project in <paramref name="projectRoot"/>
    /// itself, not to a package installed there or to the standard library.
    /// </summary>
    public static bool IsOwn(string? file, string projectRoot) =>
        file != null && !file.StartsWith(ResolveLibsPass.EmbeddedRoot, StringComparison.Ordinal) && ModuleBelow(projectRoot, file) != null;

    /// <summary>Whether <paramref name="path"/> leads through a <c>nebra_modules</c> directory.</summary>
    public static bool IsInstalled(string path) => path.Replace('\\', '/').Split('/').Contains(InstalledPackages.ModulesDirName);

    /// <summary>Removes <c>.d.neb</c> or whatever else the name of a file ends with.</summary>
    public static string WithoutExtension(string path)
    {
        var extension = PreparsedFile.IsDeclarationPath(path) ? ".d.neb" : Path.GetExtension(path);
        return path[..^extension.Length];
    }
}
