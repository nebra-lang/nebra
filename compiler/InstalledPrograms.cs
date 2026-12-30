using System.Diagnostics;

namespace Nebra;

/// <summary>A program of the installation and the file of a release that takes its place.</summary>
internal sealed record ProgramUpdate(string Target, string Source);

/// <summary>
/// The programs an installation of Nebra consists of. On Windows <c>nebra.exe</c> and
/// <c>neb.exe</c> are files of their own, everywhere else <c>neb</c> is a link to <c>nebra</c>.
/// </summary>
internal static class InstalledPrograms
{
    private const string BackupExtension = ".old";
    private const string UnfinishedExtension = ".new";

    private const UnixFileMode ProgramMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private static readonly string[] WindowsNames = ["nebra.exe", "neb.exe"];

    /// <summary>
    /// Finds what the content of a release replaces: the program that is running, whatever its
    /// name is, and on Windows the other one next to it. Empty when the release holds no program.
    /// </summary>
    /// <param name="running">The path of the program that is running.</param>
    /// <param name="release">The directory the archive of the release was extracted to.</param>
    /// <param name="isWindows">Whether the installation is one for Windows.</param>
    /// <param name="belongsToNebra">Tells a program of Nebra from another one with the same name.</param>
    public static IReadOnlyList<ProgramUpdate> FindUpdates(string running, string release, bool isWindows, Func<string, bool> belongsToNebra)
    {
        if (FindFile(release, isWindows ? "nebra.exe" : "nebra") is not { } program) return [];
        if (!isWindows) return [new ProgramUpdate(running, program)];

        var others = OthersNextTo(running).Where(path => File.Exists(path) && belongsToNebra(path));
        return others.Prepend(running).Select(path => new ProgramUpdate(path, FindFile(release, Path.GetFileName(path)) ?? program)).ToList();
    }

    /// <summary>Whether the version information of a Windows program names Nebra, as <c>install.ps1</c> checks it.</summary>
    public static bool BelongsToNebra(string path) =>
        string.Equals(FileVersionInfo.GetVersionInfo(path).OriginalFilename, "nebra.dll", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Puts the new programs in place, all of them or none. A running program can be replaced
    /// by a rename: Unix keeps the old file until the program ends, and Windows allows to move it
    /// out of the way, where <see cref="DeleteBackups"/> finds it the next time.
    /// </summary>
    public static void Replace(IReadOnlyList<ProgramUpdate> updates, bool isWindows)
    {
        if (!isWindows)
        {
            foreach (var update in updates) ReplaceByRename(update);
            return;
        }

        var moved = new List<string>();
        try
        {
            foreach (var (target, source) in updates)
            {
                TryDelete(target + BackupExtension);
                File.Move(target, target + BackupExtension);
                moved.Add(target);
                File.Copy(source, target);
            }
        }
        catch
        {
            foreach (var target in moved) TryRestore(target);
            throw;
        }
    }

    /// <summary>
    /// Whether <paramref name="error"/> says that a program is in use, which ends with the programs
    /// using it. Nothing else that fails gets better by waiting.
    /// </summary>
    public static bool IsInUse(Exception error, bool isWindows)
    {
        const int sharingViolation = 32, lockViolation = 33, fileExists = 80, alreadyExists = 183;
        const int deviceBusy = 16, textFileBusy = 26;

        if (error is not IOException) return false;
        return isWindows
            ? (error.HResult & 0xffff) is sharingViolation or lockViolation or fileExists or alreadyExists
            : error.HResult is deviceBusy or textFileBusy;
    }

    /// <summary>Copies the new programs over the old ones, which nobody runs any more.</summary>
    public static void Overwrite(IReadOnlyList<ProgramUpdate> updates)
    {
        foreach (var (target, source) in updates)
        {
            File.Copy(source, target, overwrite: true);
            MakeExecutable(target);
        }
    }

    /// <summary>Deletes what <see cref="Replace"/> moved out of the way on Windows, unless it is still running.</summary>
    public static void DeleteBackups(string running)
    {
        foreach (var path in OthersNextTo(running).Prepend(running)) TryDelete(path + BackupExtension);
    }

    /// <summary>Lets everybody run the program, which Windows needs no permission for.</summary>
    public static void MakeExecutable(string path)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, ProgramMode);
    }

    private static IEnumerable<string> OthersNextTo(string running)
    {
        var directory = Path.GetDirectoryName(running) ?? "";
        return WindowsNames.Where(name => !name.Equals(Path.GetFileName(running), StringComparison.OrdinalIgnoreCase))
            .Select(name => Path.Combine(directory, name));
    }

    /// <summary>
    /// Copies the new program next to the old one first. A move from another file system would
    /// write into the program that is running, which Unix refuses.
    /// </summary>
    private static void ReplaceByRename(ProgramUpdate update)
    {
        var unfinished = update.Target + UnfinishedExtension;
        try
        {
            File.Copy(update.Source, unfinished, overwrite: true);
            MakeExecutable(unfinished);
            File.Move(unfinished, update.Target, overwrite: true);
        }
        catch
        {
            TryDelete(unfinished);
            throw;
        }
    }

    private static string? FindFile(string directory, string name) =>
        Directory.EnumerateFiles(directory, name, SearchOption.AllDirectories).OrderBy(path => path.Length).FirstOrDefault();

    private static void TryRestore(string target)
    {
        try
        {
            File.Move(target + BackupExtension, target, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}
