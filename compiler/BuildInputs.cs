using Nebra.Compiler;
using Nebra.PackageManager;

namespace Nebra;

/// <summary>The files a project is built from, which nothing the build writes may replace.</summary>
internal sealed class BuildInputs
{
    private readonly HashSet<string> _files = new(SourcePaths.Comparer);
    private readonly List<string> _directories;

    private BuildInputs(string projectRoot)
    {
        _directories = [Path.Combine(projectRoot, BuildRecord.DirectoryName), Path.Combine(projectRoot, InstalledPackages.ModulesDirName)];
    }

    /// <summary>The configuration, the lock file and the installed packages of the project of <paramref name="compiler"/>, and every file it read.</summary>
    public static BuildInputs Of(NebraCompiler compiler)
    {
        var root = Path.GetFullPath(compiler.Config.ProjectRoot);
        var inputs = new BuildInputs(root);
        inputs._files.UnionWith([Path.Combine(root, ProjectDirectory.ConfigFileName), Path.Combine(root, Lockfile.FileName), .. compiler.Config.Files]);
        inputs._files.UnionWith(compiler.AllPackages.SelectMany(package => package.Files).Select(file => file.Filename).Where(Path.IsPathRooted));
        return inputs;
    }

    /// <summary>Whether <paramref name="path"/> is one of them.</summary>
    public bool Contain(string path) => _files.Contains(path) || _directories.Any(directory => SourcePaths.IsInside(path, directory));
}
