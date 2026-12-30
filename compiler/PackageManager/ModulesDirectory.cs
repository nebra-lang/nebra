using System.Globalization;
using Nebra.Runtime;

namespace Nebra.PackageManager;

/// <summary>
/// The <c>nebra_modules/</c> directory of a project, as the installer changes it. Whatever is
/// created or deleted here stays inside of the directory: names are checked, and neither the
/// directory itself nor a scope in it may be a link to somewhere else. What an installation
/// replaces is set aside until <see cref="Finish"/>, and comes back when it is disposed without,
/// or when a signal such as the one of Ctrl+C ends the process.
/// </summary>
public sealed class ModulesDirectory : IDisposable
{
    private const string SetAsideName = ".replaced";

    private readonly string _path;
    private readonly string _setAsidePath;
    private readonly Stack<(string Path, string? SetAside)> _changes = [];
    private readonly TerminationHandler _termination;
    private bool _isChanging;
    private bool _isNew;

    public ModulesDirectory(string projectDirectory)
    {
        _path = Path.Combine(projectDirectory, InstalledPackages.ModulesDirName);
        _setAsidePath = Path.Combine(_path, SetAsideName);
        _termination = new TerminationHandler(Restore);
    }

    /// <summary>Creates the directory, and refuses one that is a link, since its target belongs to someone else.</summary>
    public void Prepare()
    {
        if (IsLink(_path))
        {
            throw new PackageManagerException(
                $"'{_path}' is a symbolic link; installing would delete and replace files where it points to. Remove the link and install again.");
        }

        _isNew = !Directory.Exists(_path);
        Directory.CreateDirectory(_path);
        Delete(_setAsidePath);
        _isChanging = true;
    }

    /// <summary>Lets the changes stay after <paramref name="save"/> wrote what belongs to them. When it fails they do not.</summary>
    public void Finish(Action save)
    {
        lock (_changes)
        {
            RequireChanging();
            save();
            _isChanging = false;
            Delete(_setAsidePath);
        }
    }

    /// <summary>Takes back every change, unless <see cref="Finish"/> was called.</summary>
    public void Dispose()
    {
        _termination.Dispose();
        Restore();
    }

    private void Restore()
    {
        lock (_changes)
        {
            if (!_isChanging) return;

            _isChanging = false;
            while (_changes.TryPop(out var change))
            {
                Delete(change.Path);
                var parent = Path.GetDirectoryName(change.Path)!;
                if (change.SetAside != null)
                {
                    Directory.CreateDirectory(parent);
                    Move(change.SetAside, change.Path);
                }
                else if (parent != _path) DeleteWhenEmpty(parent);
            }

            Delete(_setAsidePath);
            if (_isNew) DeleteWhenEmpty(_path);
        }
    }

    private static void DeleteWhenEmpty(string directory)
    {
        if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
    }

    private void RequireChanging()
    {
        if (!_isChanging) throw new PackageManagerException("the installation was interrupted");
    }

    /// <summary>Makes room at <paramref name="path"/>, whose former content comes back when the installation fails.</summary>
    private void Replace(string path)
    {
        lock (_changes)
        {
            RequireChanging();

            var isTaken = Directory.Exists(path) || File.Exists(path) || IsLink(path);
            var setAside = isTaken ? Path.Combine(_setAsidePath, _changes.Count.ToString(CultureInfo.InvariantCulture)) : null;
            if (setAside != null)
            {
                Directory.CreateDirectory(_setAsidePath);
                Move(path, setAside);
            }

            _changes.Push((path, setAside));
        }
    }

    /// <summary>Moves a file, a directory or a link, also one whose target is gone.</summary>
    private static void Move(string source, string target)
    {
        if (File.Exists(source) && !IsLink(source)) File.Move(source, target);
        else Directory.Move(source, target);
    }

    /// <summary>
    /// Makes room for the package <paramref name="name"/> and returns the path it is linked at. The
    /// directory of its scope is created, and replaces a link of that name.
    /// </summary>
    public string MakeRoomFor(string name)
    {
        var path = PathFor(name);
        Replace(path);
        return path;
    }

    private string PathFor(string name)
    {
        PackageName.Require(name);
        var slash = name.IndexOf('/');
        if (slash < 0) return Path.Combine(_path, name);

        var scope = Path.Combine(_path, name[..slash]);
        if (IsLink(scope)) Replace(scope);
        Directory.CreateDirectory(scope);
        return Path.Combine(scope, name[(slash + 1)..]);
    }

    /// <summary>Deletes every package that is not named in <paramref name="installed"/>, and scopes left empty.</summary>
    public void Prune(IEnumerable<string> installed)
    {
        var kept = installed.ToHashSet(StringComparer.Ordinal);
        foreach (var entry in Directory.GetFileSystemEntries(_path))
        {
            var name = Path.GetFileName(entry);
            if (name.StartsWith('.') || kept.Contains(name)) continue;

            if (name.StartsWith('@') && Directory.Exists(entry) && !IsLink(entry))
            {
                PruneScope(entry, name, kept);
                continue;
            }

            Replace(entry);
        }
    }

    private void PruneScope(string scopeDirectory, string scope, HashSet<string> kept)
    {
        foreach (var entry in Directory.GetFileSystemEntries(scopeDirectory))
        {
            if (!kept.Contains($"{scope}/{Path.GetFileName(entry)}")) Replace(entry);
        }

        DeleteWhenEmpty(scopeDirectory);
    }

    /// <summary>Deletes a file, a directory, or a link without touching what it points to.</summary>
    internal static void Delete(string path)
    {
        if (IsLink(path))
        {
            if (OperatingSystem.IsWindows() && Directory.Exists(path)) Directory.Delete(path);
            else File.Delete(path);
        }
        else if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        else if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Whether <paramref name="path"/> is a symbolic link or junction, also one whose target is gone.</summary>
    internal static bool IsLink(string path)
    {
        return new FileInfo(path).LinkTarget != null || new DirectoryInfo(path).LinkTarget != null;
    }
}
