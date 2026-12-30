using Nebra.Configuration;

namespace Nebra;

/// <summary>
/// Copies the files and directories listed in <c>[assets]</c> into the output. A target ending in
/// a slash is a directory the file is put into under its own name.
/// </summary>
internal static class AssetCopier
{
    /// <summary>
    /// What keeps an asset of the project at <paramref name="projectRoot"/> from being copied to
    /// <paramref name="outputDirectory"/>: that it does not exist, or that its target lies outside.
    /// </summary>
    public static List<string> Problems(Config config, string projectRoot, string outputDirectory)
    {
        return config.Assets.Select(asset => Problem(asset.Key, asset.Value, projectRoot, outputDirectory)).OfType<string>().ToList();
    }

    /// <summary>Copies every asset that has none of the <see cref="Problems"/>.</summary>
    public static void Copy(Config config, string projectRoot, string outputDirectory)
    {
        foreach (var (asset, target) in config.Assets)
        {
            if (Problem(asset, target, projectRoot, outputDirectory) != null) continue;

            var source = Path.GetFullPath(Path.Combine(projectRoot, asset));
            if (Directory.Exists(source)) CopyDirectory(source, TargetOf(target, outputDirectory), Path.GetFullPath(outputDirectory));
            else CopyFile(source, FileTargetOf(source, target, outputDirectory));
        }
    }

    private static string? Problem(string asset, string target, string projectRoot, string outputDirectory)
    {
        var source = Path.GetFullPath(Path.Combine(projectRoot, asset));
        var isDirectory = Directory.Exists(source);
        if (!isDirectory && !File.Exists(source)) return $"asset '{asset}' not found";
        if (!Program.IsUnderDirectory(TargetOf(target, outputDirectory), Path.GetFullPath(outputDirectory)))
            return $"the target '{target}' of asset '{asset}' is outside of the output directory";

        var destination = isDirectory ? TargetOf(target, outputDirectory) : FileTargetOf(source, target, outputDirectory);
        if (!isDirectory && Directory.Exists(destination))
            return $"the target '{target}' of asset '{asset}' is a directory; end it with a slash to put the file into it";

        return isDirectory && File.Exists(destination) ? $"the target '{target}' of the directory '{asset}' is a file" : null;
    }

    private static string TargetOf(string target, string outputDirectory)
    {
        return Path.GetFullPath(Path.Combine(outputDirectory, target));
    }

    private static string FileTargetOf(string source, string target, string outputDirectory)
    {
        var isDirectory = Path.EndsInDirectorySeparator(target) || target.Length == 0 || Path.GetFileName(target) is "." or "..";
        var path = TargetOf(target, outputDirectory);
        return isDirectory ? Path.Combine(path, Path.GetFileName(source)) : path;
    }

    private static void CopyDirectory(string source, string destination, string outputDirectory)
    {
        var files = Directory.GetFiles(source);
        var directories = Directory.GetDirectories(source).Where(directory => directory != outputDirectory && !LeadsBack(directory)).ToList();

        Directory.CreateDirectory(destination);
        foreach (var file in files)
        {
            CopyFile(file, Path.Combine(destination, Path.GetFileName(file)));
        }

        foreach (var directory in directories)
        {
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)), outputDirectory);
        }
    }

    private static bool LeadsBack(string directory)
    {
        var target = new DirectoryInfo(directory).ResolveLinkTarget(returnFinalTarget: true);
        return target != null && Program.IsUnderDirectory(directory, target.FullName);
    }

    private static void CopyFile(string source, string destination)
    {
        if (source == destination) return;

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Delete(destination);
        File.Copy(source, destination);
    }
}
