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

        if (File.Exists(specString)) return await ReportNoTemplateAsync(specString);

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

    private static async Task<int> ReportNoTemplateAsync(string file)
    {
        await Console.Error.WriteLineAsync($"error: '{file}' is a file, but a template is a directory or a setup script (.neb or .lua).");
        return 1;
    }

    /// <summary>
    /// Creates a project with <paramref name="populate"/> in the directory at <paramref name="path"/>,
    /// which has to be empty or new, and is so again when that fails.
    /// </summary>
    private static async Task<int> CreateInAsync(string path, Func<NewProjectDirectory, Task<int>> populate)
    {
        try
        {
            using var project = new NewProjectDirectory(path);
            var result = await populate(project);
            if (result == 0) project.Finish();
            return result;
        }
        catch (Exception exception) when (exception is PackageManagerException or IOException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync($"error: {exception.Message}");
            return 1;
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
        return CreateInAsync(directory, project => RunOrSaveSetupAsync(scriptPath, project, opts));
    }

    private static async Task<int> RunOrSaveSetupAsync(string scriptPath, NewProjectDirectory project, CreateOptions opts)
    {
        if (!opts.SkipSetup) return await RunSetupAsync(scriptPath, project);

        File.Copy(scriptPath, Path.Combine(project.Path, Path.GetFileName(scriptPath)));
        Console.WriteLine($"Setup script saved to '{project.Path}/{Path.GetFileName(scriptPath)}'. Setup skipped.");
        return 0;
    }

    /// <summary>
    /// Creates a project from a template directory on disk, running its setup script if it has one.
    /// </summary>
    private static async Task<int> CreateFromLocalDirectoryAsync(string templateDir, CreateOptions opts)
    {
        var targetDir = Path.GetFullPath(opts.TargetDirectory ?? new DirectoryInfo(templateDir).Name);
        if (SourcePaths.IsInside(targetDir, templateDir))
        {
            await Console.Error.WriteLineAsync($"error: the project directory '{targetDir}' cannot be inside the template '{templateDir}'.");
            return 1;
        }

        return await CreateInAsync(targetDir, project => PopulateAsync(templateDir, project, opts, skippedDirectory: Path.Combine(templateDir, "out")));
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
        return await CreateInAsync(opts.TargetDirectory ?? DeriveDirFromUrl(url), project => DownloadSetupAsync(url, project, opts));
    }

    private static async Task<int> DownloadSetupAsync(string url, NewProjectDirectory project, CreateOptions opts)
    {
        var fileName = Path.GetFileName(new Uri(url).AbsolutePath);
        if (string.IsNullOrEmpty(fileName)) fileName = "setup.neb";
        using var download = new TemporaryDirectory("nebra-create-url");
        var setupPath = Path.Combine(download.Path, fileName);
        try
        {
            Console.WriteLine($"Downloading {url}...");
            await File.WriteAllTextAsync(setupPath, await Http.GetStringAsync(url));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new PackageManagerException($"failed to download setup script: {exception.Message}");
        }

        return await RunOrSaveSetupAsync(setupPath, project, opts);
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
            if (File.Exists(src)) return await ReportNoTemplateAsync(spec.Path!);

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

        return await CreateInAsync(opts.TargetDirectory ?? spec.Repo ?? "template", project => FetchTemplateAsync(spec, project, opts));
    }

    private async Task<int> FetchTemplateAsync(PackageSpec spec, NewProjectDirectory project, CreateOptions opts)
    {
        using var staging = new TemporaryDirectory("nebra-create");
        var template = Path.Combine(staging.Path, "template");
        Console.WriteLine($"Fetching {spec}...");
        using (await HomeLock.ForUsingCacheAsync())
        {
            await _fetcher.ExportAsync(spec, template, opts.Offline);
        }

        return await PopulateAsync(template, project, opts);
    }

    /// <summary>
    /// Final step of every `nebra create` flow. Receives the populated staging
    /// dir, decides whether to run a setup script or do a bulk copy, and
    /// leaves <paramref name="project"/> containing only what the user
    /// actually wants:
    /// <list type="bullet">
    ///   <item><description>If staging has a <c>setup.neb</c>/<c>setup.lua</c>, run it in the directory of the project
    ///     (which stays empty until the script writes files into it). The template's
    ///     own source files never land in the project.</description></item>
    ///   <item><description>If staging has no setup script, copy staging to target verbatim
    ///     (classic template-without-setup mode), without <paramref name="skippedDirectory"/>, where
    ///     a template that is worked on has its build output.</description></item>
    /// </list>
    /// </summary>
    private static async Task<int> PopulateAsync(string stagingDir, NewProjectDirectory project, CreateOptions opts, string? skippedDirectory = null)
    {
        var setupPath = new[] { "setup.neb", "setup.lua" }.Select(name => Path.Combine(stagingDir, name)).FirstOrDefault(File.Exists);
        if (setupPath != null && !opts.SkipSetup) return await RunSetupAsync(setupPath, project);

        DirectoryTree.Of(stagingDir, directory => Path.GetFileName(directory) is ".git" or "nebra_modules" or BuildRecord.DirectoryName || skippedDirectory != null && SourcePaths.IsSame(directory, skippedDirectory)).CopyTo(project.Path);
        if (setupPath != null) Console.WriteLine($"Template copied to '{project.Path}'. Setup skipped.");
        else ReportCreated(project);
        return 0;
    }

    /// <summary>
    /// Runs a setup script in the directory of <paramref name="project"/>, compiling it first when it
    /// is written in Nebra. It can import modules that lie next to it. The project is made when the
    /// script comes to its end. One that calls <c>os.exit</c> has made it when it wrote something and
    /// does not report a failure.
    /// </summary>
    private static async Task<int> RunSetupAsync(string setupPath, NewProjectDirectory project)
    {
        var originalDirectory = Environment.CurrentDirectory;
        var scriptDirectory = Path.GetDirectoryName(setupPath)!;
        using var compiled = new TemporaryDirectory("nebra-setup");
        try
        {
            Environment.CurrentDirectory = project.Path;

            var luaPath = setupPath;
            var locations = new SourceLocations();
            if (setupPath.EndsWith(".neb", StringComparison.OrdinalIgnoreCase))
            {
                if (!await CompileSetupAsync(setupPath, compiled.Path, locations)) return 1;
                luaPath = Path.Combine(compiled.Path, Path.ChangeExtension(Path.GetFileName(setupPath), ".lua"));
            }

            using var runtime = new NebraRuntime { Command = "nebra create", ErrorTranslator = locations.Translate };
            runtime.AddPackagePath(project.Path, compiled.Path, scriptDirectory);
            runtime.SetArguments([]);
            runtime.BeforeExit(succeeded =>
            {
                compiled.Delete();
                if (succeeded && !project.IsEmpty) project.Finish();
                project.Dispose();
            });
            if (!runtime.RunFile(luaPath)) return 1;

            Console.WriteLine();
            ReportCreated(project);
            return 0;
        }
        finally
        {
            Environment.CurrentDirectory = originalDirectory;
        }
    }

    private static void ReportCreated(NewProjectDirectory project) =>
        Console.WriteLine($"{Terminal.StyleOf(32)}✓{Terminal.StyleOf(0)} Project created at {project.Path}");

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
            if (compiler.Layout.OutputPathOf(file, outputDirectory) is not { } luaPath) continue;

            Directory.CreateDirectory(Path.GetDirectoryName(luaPath)!);
            await File.WriteAllTextAsync(luaPath, file.GeneratedLua);
            locations.Add(luaPath, Path.GetRelativePath(compiler.Layout.BaseDirectory, file.Filename!), file.GeneratedLineSources ?? []);
        }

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
}
