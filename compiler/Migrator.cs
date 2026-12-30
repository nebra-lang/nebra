using Nebra.Compiler;
using Nebra.Configuration;

namespace Nebra;

/// <summary>
/// Migrates a project written for the old <c>lux</c> toolchain to Nebra.
/// <para>
/// The rename touches file names (<c>*.lux</c>, <c>lux.toml</c>, <c>lux.lock</c>) and a fixed set
/// of names inside text files, see <see cref="MigratedText"/>. A user's own identifier called
/// <c>lux</c> or a sentence mentioning lux meters survives untouched.
/// </para>
/// </summary>
public static class Migrator
{
    /// <summary>Directory the pre-migration copy is written to.</summary>
    private const string BackupDirName = ".nebra-migrate-backup";

    /// <summary>Directories never descended into, whatever the project layout is.</summary>
    private static readonly string[] SkippedDirs =
    [
        ".git", ".svn", ".hg", "node_modules", "lux_modules", "nebra_modules",
        "bin", "obj", BackupDirName
    ];

    /// <summary>
    /// File types whose contents are rewritten. Everything else is only ever renamed. Build and
    /// codegen scripts are included because they routinely emit or glob for <c>.lux</c> paths, and
    /// leaving those behind would have the script recreate the old layout on its next run.
    /// </summary>
    private static readonly string[] TextExtensions =
    [
        ".lux", ".neb", ".lua", ".toml", ".md", ".json", ".yml", ".yaml",
        ".sh", ".fish", ".ps1", ".bat", ".cmd", ".txt", ".gitignore", ".gitattributes", ".editorconfig",
        ".js", ".mjs", ".cjs", ".ts", ".py"
    ];

    private sealed record Rename(string From, string To);

    /// <summary>The new content of a file, which is written after the file was renamed to <paramref name="Path"/>.</summary>
    private sealed record Edit(string Path, byte[] Content, int Replacements);

    /// <summary>The files of a project, and the symbolic links in it, which are not followed.</summary>
    private sealed record ProjectTree(List<string> Files, List<string> Links);

    /// <summary>
    /// Entry point for <c>nebra migrate</c>. Accepts <c>--dry-run</c> to report the plan without
    /// writing, <c>--no-backup</c> to skip the safety copy, and an optional project directory
    /// (defaults to the current one).
    /// </summary>
    public static int Run(string[] args)
    {
        var dryRun = false;
        var noBackup = false;
        string? target = null;

        foreach (var arg in args)
        {
            switch (arg)
            {
                case "--dry-run" or "-n":
                    dryRun = true;
                    break;
                case "--no-backup":
                    noBackup = true;
                    break;
                default:
                    if (arg.StartsWith('-') || target != null)
                    {
                        Console.Error.WriteLine($"Unexpected argument '{arg}'. Run 'nebra migrate --help'.");
                        return 1;
                    }
                    target = arg;
                    break;
            }
        }

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target ?? Environment.CurrentDirectory));
        if (!Directory.Exists(root))
        {
            Console.Error.WriteLine($"Directory not found: {root}");
            return 1;
        }

        var changes = new FileChanges();
        try
        {
            var exitCode = Migrate(root, dryRun, noBackup, changes);
            changes.Finish();
            return exitCode;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            changes.Dispose();
            Console.Error.WriteLine($"Migration stopped: {exception.Message}");
            if (changes.Problem == null) Console.Error.WriteLine("The project is as it was before.");
            else ReportHalfMigrated(root, changes.Problem);
            return 1;
        }
    }

    private static void ReportHalfMigrated(string root, string problem)
    {
        Console.Error.WriteLine($"What was changed so far could not be undone: {problem}");
        if (Directory.Exists(Path.Combine(root, BackupDirName)))
            Console.Error.WriteLine($"The files as they were before are in {BackupDirName}/.");
    }

    private static int Migrate(string root, bool dryRun, bool noBackup, FileChanges changes)
    {
        if (!TryFindOutputDirectory(root, out var output)) return 1;

        var tree = Collect(root, output);
        var isProject = File.Exists(Path.Combine(root, "lux.toml")) || File.Exists(Path.Combine(root, "nebra.toml"));
        if (!isProject && !tree.Files.Any(file => file.EndsWith(".lux", StringComparison.OrdinalIgnoreCase)))
        {
            Console.Error.WriteLine($"No lux.toml and no *.lux files under {root}.");
            Console.Error.WriteLine("Nothing to migrate. Point migrate at the project root.");
            return 1;
        }

        Console.WriteLine($"Scanning {root}");
        Console.WriteLine();

        var renames = tree.Files.Select(path => new Rename(path, TargetName(path))).Where(rename => rename.From != rename.To).ToList();
        var edits = tree.Files.Where(IsTextFile).Select(EditOf).OfType<Edit>().ToList();

        foreach (var rename in renames)
            Console.WriteLine($"  rename  {RelativePath(root, rename.From),-44} -> {RelativePath(root, rename.To)}");
        foreach (var edit in edits)
            Console.WriteLine($"  edit    {RelativePath(root, edit.Path),-44}    {edit.Replacements} replacement(s)");
        foreach (var link in tree.Links)
            Console.WriteLine($"  link    {RelativePath(root, link),-44}    not followed, check it by hand");

        var hasLegacyModules = Directory.Exists(Path.Combine(root, "lux_modules"));
        if (renames.Count == 0 && edits.Count == 0 && !hasLegacyModules)
        {
            Console.WriteLine("  nothing to do, this project already looks like Nebra");
            return 0;
        }

        Console.WriteLine();
        if (FindObstacles(root, renames, needsBackup: !dryRun && !noBackup) is { Count: > 0 } obstacles)
        {
            foreach (var obstacle in obstacles) Console.Error.WriteLine(obstacle);
            Console.Error.WriteLine("Nothing written.");
            return 1;
        }

        if (!dryRun && !noBackup)
        {
            CopyFiles(root, tree.Files, Path.Combine(root, BackupDirName), changes);
            Console.WriteLine($"Backup written to {BackupDirName}/");
        }

        if (!dryRun)
        {
            foreach (var rename in renames) changes.Move(rename.From, rename.To);
            foreach (var edit in edits) changes.Write(edit.Path, edit.Content);
        }

        Console.WriteLine($"{renames.Count} rename(s), {edits.Count} file(s) edited, {edits.Sum(edit => edit.Replacements)} replacement(s).");
        if (hasLegacyModules) PrintModulesNote();
        if (dryRun)
        {
            Console.WriteLine("Nothing written (--dry-run).");
            return 0;
        }

        Console.WriteLine();
        Console.WriteLine("Migration complete. Run 'nebra build' to verify.");
        return 0;
    }

    /// <summary>Describes everything that would stop the migration after it has begun.</summary>
    private static List<string> FindObstacles(string root, List<Rename> renames, bool needsBackup)
    {
        var obstacles = renames.Where(rename => Path.Exists(rename.To))
            .Select(rename => $"Refusing to overwrite existing {RelativePath(root, rename.To)} with {RelativePath(root, rename.From)}.").ToList();
        obstacles.AddRange(renames.GroupBy(rename => rename.To).Where(group => group.Count() > 1)
            .Select(group => $"More than one file would become {RelativePath(root, group.Key)}: {string.Join(", ", group.Select(rename => RelativePath(root, rename.From)))}."));
        if (needsBackup && Path.Exists(Path.Combine(root, BackupDirName)))
            obstacles.Add($"{BackupDirName}/ already exists. Remove it or pass --no-backup.");
        return obstacles;
    }

    private static void PrintModulesNote()
    {
        Console.WriteLine();
        Console.WriteLine("  note  lux_modules/ was left untouched because its contents are fetched,");
        Console.WriteLine("        not authored. Delete it and run 'nebra install' to refetch.");
    }

    /// <summary>
    /// Finds the directory of the generated Lua, which is not migrated: null when the sources are in
    /// it as well. Nobody knows where it is when the configuration cannot be read, which is reported.
    /// </summary>
    private static bool TryFindOutputDirectory(string root, out string? output)
    {
        output = null;
        var configPath = new[] { "lux.toml", "nebra.toml" }.Select(name => Path.Combine(root, name)).FirstOrDefault(File.Exists);
        var config = configPath == null ? new Config() : Config.LoadFromFile(configPath);
        if (config == null)
        {
            Console.Error.WriteLine($"{RelativePath(root, configPath!)} says which files are generated, so it has to be correct before the project can be migrated.");
            Console.Error.WriteLine("Nothing written.");
            return false;
        }

        var generated = FullPath(config.Output);
        if (!SourcePaths.IsInside(FullPath(config.Source), generated)) output = generated;
        return true;

        string FullPath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, path)));
    }

    private static ProjectTree Collect(string root, string? output)
    {
        var tree = new ProjectTree([], []);
        Walk(new DirectoryInfo(root));
        tree.Files.Sort(StringComparer.Ordinal);
        tree.Links.Sort(StringComparer.Ordinal);
        return tree;

        void Walk(DirectoryInfo directory)
        {
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                var isSkipped = entry is DirectoryInfo && (SkippedDirs.Contains(entry.Name, StringComparer.OrdinalIgnoreCase) || output != null && SourcePaths.IsSame(entry.FullName, output));
                if (isSkipped) continue;

                if (entry.LinkTarget != null) tree.Links.Add(entry.FullName);
                else if (entry is DirectoryInfo child) Walk(child);
                else tree.Files.Add(entry.FullName);
            }
        }
    }

    private static string TargetName(string path)
    {
        var name = Path.GetFileName(path);
        var renamed = name switch
        {
            "lux.toml" => "nebra.toml",
            "lux.lock" => "nebra.lock",
            _ when name.EndsWith(".lux", StringComparison.OrdinalIgnoreCase) => name[..^4] + ".neb",
            _ => name,
        };

        return Path.Combine(Path.GetDirectoryName(path)!, renamed);
    }

    private static bool IsTextFile(string path) => TextExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns the rewritten file, or null when nothing in it changes or it is not a text.</summary>
    private static Edit? EditOf(string path)
    {
        var content = File.ReadAllBytes(path);
        if (Array.IndexOf(content, (byte)0, 0, Math.Min(content.Length, 8000)) >= 0) return null;

        var (rewritten, replacements) = MigratedText.Rewrite(content, Path.GetExtension(path));
        return replacements > 0 ? new Edit(TargetName(path), rewritten, replacements) : null;
    }

    private static void CopyFiles(string root, List<string> files, string destination, FileChanges changes)
    {
        changes.CreateDirectory(destination);
        foreach (var file in files)
        {
            var copy = Path.Combine(destination, RelativePath(root, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
    }

    private static string RelativePath(string root, string path) => Path.GetRelativePath(root, path);
}
