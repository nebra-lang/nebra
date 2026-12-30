using System.Net.Http;
using Nebra.Compiler;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.Runtime;

namespace Nebra.PackageManager;

public sealed class CreateOptions
{
    public string? TargetDirectory { get; init; }
    public bool SkipSetup { get; init; }
    public bool NoRegistryCache { get; init; }
    public bool Offline { get; init; }
}

/// <summary>
/// Implements <c>nebra create &lt;spec&gt; [dir]</c>: resolves a template source -
/// either a direct URL pointing at a <c>setup.neb</c>/<c>setup.lua</c> file or a
/// package spec handled by the normal package manager pipeline - materialises it
/// into a fresh directory, then runs its setup script via <see cref="NebraRuntime"/>.
/// </summary>
public sealed class ProjectCreator
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly GitFetcher _fetcher = new();

    public async Task<int> CreateAsync(string specString, CreateOptions opts)
    {
        if (string.IsNullOrWhiteSpace(specString))
        {
            await Console.Error.WriteLineAsync("error: missing template specifier. Usage: nebra create <spec_or_url> [dir]");
            return 1;
        }

        if (IsDirectScriptUrl(specString))
            return await CreateFromDirectUrlAsync(specString, opts);

        if (IsSetupScript(specString) && File.Exists(specString))
            return await CreateFromLocalScriptAsync(Path.GetFullPath(specString), opts);

        if (Directory.Exists(specString))
            return await CreateFromLocalDirectoryAsync(Path.GetFullPath(specString), opts);

        if (NamesLocalFile(specString))
        {
            await Console.Error.WriteLineAsync($"error: '{specString}' does not exist.");
            return 1;
        }

        return await CreateFromPackageSpecAsync(specString, opts);
    }

    /// <summary>
    /// Whether <paramref name="specString"/> can only be meant as a path, so that it is not looked up
    /// in the registry when nothing is there. <c>gh:owner/inspect.lua</c> is a repository.
    /// </summary>
    private static bool NamesLocalFile(string specString)
    {
        return PackageSpec.LooksLikePath(specString) || (IsSetupScript(specString) && specString.IndexOfAny([':', '@']) < 0);
    }

    /// <summary>
    /// Creates a project with <paramref name="populate"/> in the directory at <paramref name="path"/>,
    /// which has to be empty or new. A directory that stays empty because that failed is removed again.
    /// </summary>
    private static async Task<int> CreateInAsync(string path, Func<string, Task<int>> populate)
    {
        var targetDir = Path.GetFullPath(path);
        var existed = Directory.Exists(targetDir);
        if (!EnsureEmptyDirectory(targetDir, out var problem))
        {
            await Console.Error.WriteLineAsync($"error: {problem}");
            return 1;
        }

        var result = 1;
        try
        {
            return result = await populate(targetDir);
        }
        finally
        {
            if (result != 0 && !existed && !Directory.EnumerateFileSystemEntries(targetDir).Any()) Directory.Delete(targetDir);
        }
    }

    private static bool IsSetupScript(string path)
    {
        return path.EndsWith(".neb", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".lua", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Runs a setup script from disk, such as one being written, the way a downloaded one is run.
    /// The project directory defaults to the name of the directory the script is in.
    /// </summary>
    private static Task<int> CreateFromLocalScriptAsync(string scriptPath, CreateOptions opts)
    {
        var directory = opts.TargetDirectory ?? Path.GetFileName(Path.GetDirectoryName(scriptPath)) ?? "project";
        return CreateInAsync(directory, targetDir => RunOrSaveSetupAsync(scriptPath, targetDir, opts));
    }

    private static async Task<int> RunOrSaveSetupAsync(string scriptPath, string targetDir, CreateOptions opts)
    {
        if (!opts.SkipSetup) return await RunSetupAsync(scriptPath, targetDir);

        File.Copy(scriptPath, Path.Combine(targetDir, Path.GetFileName(scriptPath)));
        Console.WriteLine($"Setup script saved to '{targetDir}/{Path.GetFileName(scriptPath)}'. Setup skipped.");
        return 0;
    }

    /// <summary>
    /// Creates a project from a template directory on disk, running its setup script if it has one.
    /// </summary>
    private static async Task<int> CreateFromLocalDirectoryAsync(string templateDir, CreateOptions opts)
    {
        var targetDir = Path.GetFullPath(opts.TargetDirectory ?? new DirectoryInfo(templateDir).Name);
        if (targetDir.StartsWith(templateDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            await Console.Error.WriteLineAsync($"error: the project directory '{targetDir}' cannot be inside the template '{templateDir}'.");
            return 1;
        }

        return await CreateInAsync(targetDir, directory => PopulateTargetDirAsync(templateDir, directory, opts, skippedDirectory: Path.Combine(templateDir, "out")));
    }

    private static bool IsDirectScriptUrl(string spec)
    {
        if (!spec.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !spec.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return false;

        var path = spec.Split('?', '#')[0];
        return path.EndsWith(".neb", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".lua", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<int> CreateFromDirectUrlAsync(string url, CreateOptions opts)
    {
        return await CreateInAsync(opts.TargetDirectory ?? DeriveDirFromUrl(url), targetDir => DownloadSetupAsync(url, targetDir, opts));
    }

    private static async Task<int> DownloadSetupAsync(string url, string targetDir, CreateOptions opts)
    {
        var fileName = Path.GetFileName(new Uri(url).AbsolutePath);
        if (string.IsNullOrEmpty(fileName)) fileName = "setup.neb";
        var tempDir = Path.Combine(Path.GetTempPath(), "nebra-create-url-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        var setupPath = Path.Combine(tempDir, fileName);

        try
        {
            Console.WriteLine($"Downloading {url}...");
            var content = await Http.GetStringAsync(url);
            await File.WriteAllTextAsync(setupPath, content);

            return await RunOrSaveSetupAsync(setupPath, targetDir, opts);
        }
        catch (Exception ex) when (ex is not PackageManagerException)
        {
            await Console.Error.WriteLineAsync($"error: failed to download setup script: {ex.Message}");
            return 1;
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private async Task<int> CreateFromPackageSpecAsync(string specString, CreateOptions opts)
    {
        PackageSpec spec;
        try { spec = PackageSpec.Parse(specString); }
        catch (PackageManagerException ex)
        {
            await Console.Error.WriteLineAsync($"error: {ex.Message}");
            return 1;
        }

        if (spec.Kind == SpecKind.Alias)
        {
            try
            {
                spec = await Registry.FindAsync(spec, opts.NoRegistryCache, opts.Offline);
            }
            catch (PackageManagerException ex)
            {
                await Console.Error.WriteLineAsync($"error: {ex.Message}");
                return 1;
            }
        }

        if (spec.Kind == SpecKind.File)
        {
            var src = Path.GetFullPath(spec.Path!);
            if (!Directory.Exists(src))
            {
                await Console.Error.WriteLineAsync($"error: file spec path does not exist: {src}");
                return 1;
            }

            return await CreateFromLocalDirectoryAsync(src, opts);
        }

        if (spec.Kind != SpecKind.Git)
        {
            await Console.Error.WriteLineAsync("error: unsupported spec type for `nebra create`.");
            return 1;
        }

        if (!await GitRunner.IsAvailableAsync())
        {
            await Console.Error.WriteLineAsync("error: 'git' not found on PATH. Install git and retry.");
            return 1;
        }

        return await CreateInAsync(opts.TargetDirectory ?? spec.Repo ?? "template", targetDir => FetchTemplateAsync(spec, targetDir, opts));
    }

    private async Task<int> FetchTemplateAsync(PackageSpec spec, string targetDir, CreateOptions opts)
    {
        var stagingDir = Path.Combine(Path.GetTempPath(), "nebra-create-stage-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(NebraHome.GitCacheRoot);

            Console.WriteLine($"Fetching {spec}...");
            var barePath = await _fetcher.EnsureBareCloneAsync(spec, opts.Offline);
            var (commit, _) = await _fetcher.ResolveSpecAsync(barePath, spec);
            await _fetcher.EnsureSnapshotAsync(barePath, commit, stagingDir, spec.Subdir, forceFresh: true);

            return await PopulateTargetDirAsync(stagingDir, targetDir, opts);
        }
        catch (PackageManagerException ex)
        {
            await Console.Error.WriteLineAsync($"error: {ex.Message}");
            return 1;
        }
        finally
        {
            try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Final step of every `nebra create` flow. Receives the populated staging
    /// dir, decides whether to run a setup script or do a bulk copy, and
    /// leaves <paramref name="targetDir"/> containing only what the user
    /// actually wants:
    /// <list type="bullet">
    ///   <item><description>If staging has a <c>setup.neb</c>/<c>setup.lua</c>, run it with CWD=<paramref name="targetDir"/>
    ///     (which stays empty until the script writes files into it). The template's
    ///     own source files never land in the project.</description></item>
    ///   <item><description>If staging has no setup script, copy staging to target verbatim
    ///     (classic template-without-setup mode), without <paramref name="skippedDirectory"/>, where
    ///     a template that is worked on has its build output.</description></item>
    /// </list>
    /// </summary>
    private static async Task<int> PopulateTargetDirAsync(string stagingDir, string targetDir, CreateOptions opts, string? skippedDirectory = null)
    {
        var setupNebra = Path.Combine(stagingDir, "setup.neb");
        var setupLua = Path.Combine(stagingDir, "setup.lua");
        string? setupPath = File.Exists(setupNebra) ? setupNebra
                         : File.Exists(setupLua) ? setupLua
                         : null;

        Directory.CreateDirectory(targetDir);

        if (setupPath != null && !opts.SkipSetup)
        {
            return await RunSetupAsync(setupPath, targetDir);
        }

        CopyDirectory(stagingDir, targetDir, skippedDirectory);
        if (setupPath != null && opts.SkipSetup)
        {
            Console.WriteLine($"Template copied to '{targetDir}'. Setup skipped.");
        }
        return 0;
    }

    /// <summary>
    /// Runs a setup script in <paramref name="projectDir"/>, compiling it first when it is written in
    /// Nebra. It can import modules that lie next to it.
    /// </summary>
    private static async Task<int> RunSetupAsync(string setupPath, string projectDir)
    {
        var originalDirectory = Environment.CurrentDirectory;
        var scriptDirectory = Path.GetDirectoryName(setupPath)!;
        using var compiled = new TemporaryDirectory("nebra-setup");
        try
        {
            Environment.CurrentDirectory = projectDir;

            var luaPath = setupPath;
            var locations = new SourceLocations();
            if (setupPath.EndsWith(".neb", StringComparison.OrdinalIgnoreCase))
            {
                if (!await CompileSetupAsync(setupPath, compiled.Path, locations)) return 1;
                luaPath = Path.Combine(compiled.Path, Path.ChangeExtension(Path.GetFileName(setupPath), ".lua"));
            }

            using var runtime = new NebraRuntime { Command = "nebra create", ErrorTranslator = locations.Translate };
            runtime.AddPackagePath(projectDir, compiled.Path, scriptDirectory);
            runtime.SetArguments([]);
            runtime.BeforeExit(compiled.Delete);
            if (!runtime.RunFile(luaPath)) return 1;

            Console.WriteLine();
            Console.WriteLine($"\x1b[32m✓\x1b[0m Project created at {projectDir}");
            return 0;
        }
        finally
        {
            Environment.CurrentDirectory = originalDirectory;
        }
    }

    private static async Task<bool> CompileSetupAsync(string setupPath, string outputDirectory, SourceLocations locations)
    {
        var compiler = new NebraCompiler { Config = new Config { ProjectRoot = Path.GetDirectoryName(setupPath)!, Source = "." } };
        compiler.AddSource(setupPath);
        if (!compiler.Compile())
        {
            foreach (var diagnostic in compiler.Diagnostics.Diagnostics)
                await Console.Error.WriteLineAsync(DiagnosticRenderer.Render(diagnostic) + "\n");
            await Console.Error.WriteLineAsync($"error: failed to compile {Path.GetFileName(setupPath)}.");
            return false;
        }

        foreach (var file in compiler.AllPackages.SelectMany(package => package.Files))
        {
            if (file.GeneratedLua == null || string.IsNullOrEmpty(file.Filename)) continue;

            var path = Path.GetRelativePath(Path.GetDirectoryName(setupPath)!, file.Filename);
            if (path.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(path)) continue;

            var luaPath = Path.Combine(outputDirectory, Path.ChangeExtension(path, ".lua"));
            Directory.CreateDirectory(Path.GetDirectoryName(luaPath)!);
            await File.WriteAllTextAsync(luaPath, file.GeneratedLua);
            locations.Add(luaPath, path, file.GeneratedLineSources ?? []);
        }

        return true;
    }

    private static bool EnsureEmptyDirectory(string path, out string error)
    {
        error = "";
        if (Directory.Exists(path))
        {
            if (Directory.EnumerateFileSystemEntries(path).Any())
            {
                error = $"target directory '{path}' already exists and is not empty.";
                return false;
            }
            return true;
        }

        if (File.Exists(path))
        {
            error = $"target path '{path}' exists as a file.";
            return false;
        }

        Directory.CreateDirectory(path);
        return true;
    }

    private static string DeriveDirFromUrl(string url)
    {
        try
        {
            var uri = new Uri(url);
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (var i = segments.Length - 1; i >= 0; i--)
            {
                var seg = segments[i];
                if (seg.EndsWith(".neb", StringComparison.OrdinalIgnoreCase) ||
                    seg.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                    continue;
                return seg;
            }
            if (segments.Length >= 2) return segments[^2];
        }
        catch { }
        return "nebra-template";
    }

    private static void CopyDirectory(string source, string destination, string? skippedDirectory)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            var target = Path.Combine(destination, Path.GetFileName(file));
            File.Copy(file, target, overwrite: true);
        }
        foreach (var dir in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(dir);
            if (name is ".git" or "nebra_modules" || dir == skippedDirectory) continue;
            CopyDirectory(dir, Path.Combine(destination, name), skippedDirectory);
        }
    }
}
