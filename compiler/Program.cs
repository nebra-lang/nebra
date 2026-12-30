using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Nebra.Compiler;
using Nebra.Compiler.Passes;
using Nebra.Configuration;
using Nebra.LPS;
using Nebra.PackageManager;
using Nebra.Runtime;

namespace Nebra;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            return await RunCommandAsync(args);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync($"error: {exception.Message}");
            return 1;
        }
    }

    private static async Task<int> RunCommandAsync(string[] args)
    {
#if DEBUG
        if (args.Length > 0 && args[0] == "--test")
        {
            var testFile = Path.Combine(Environment.CurrentDirectory, "..", "..", "test.neb");
            return await RunBuildAsync([testFile]);
        }
#endif

        if (Trampoline.TryForward(args) is { } forwarded)
            return forwarded;

        Upgrader.CleanupStaleBackup();

        var command = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
        if (command == "--version") command = "version";
        var arguments = ProjectDirectory.Enter(command, args.Skip(1).ToArray());

        var exit = CommandHelp.TryAnswer(command, args.Skip(1).ToArray()) ?? command switch
        {
            "build" => await RunBuildAsync(arguments),
            "watch" => await RunWatchAsync(arguments),
            "run" => await RunExecuteAsync(arguments),
            "lps" => await RunLpsAsync(),
            "init" => RunInit(),
            "migrate" => Migrator.Run(arguments),
            "create" => await RunCreateAsync(arguments),
            "install" => await RunInstallAsync(arguments),
            "add" => await RunAddAsync(arguments),
            "remove" or "rm" => await RunRemoveAsync(arguments),
            "registry" => await RunRegistryAsync(arguments),
            "pm" => await RunPmAsync(arguments),
            "docs" => await RunDocsAsync(arguments),
            "test" => await RunTestAsync(arguments),
            "compile" => await RunCompileAsync(arguments),
            "repl" => await RunReplAsync(arguments),
            "upgrade" => await Upgrader.RunUpgradeAsync(arguments),
            "check" => await Upgrader.RunCheckAsync(),
            "_upgrade_apply" => await Upgrader.RunDeferredApplyAsync(arguments),
            "login" => await GitHubLogin.LoginAsync(),
            "logout" => GitHubLogin.Logout(),
            "whoami" => await GitHubLogin.WhoAmIAsync(),
            "publish" => await RunPublishAsync(arguments),
            "unpublish" => await RunUnpublishAsync(arguments),
            "scope" => await RunScopeAsync(arguments),
            "use" => Trampoline.RunUse(arguments),
            "unuse" => Trampoline.RunUnuse(),
            "version" => RunVersion(),
            _ => RunUnknown(command)
        };

        if (command is "version" or "help") await Upgrader.MaybeShowUpdateNoticeAsync();

        return exit;
    }

    private static async Task<int> RunBuildAsync(string[] args)
    {
        var sources = SourceArguments.Parse(args, ProjectDirectory.StartedIn);
        var unknown = sources.Others.Where(argument => argument != "--no-clean")
            .Select(argument => $"unexpected argument '{argument}'. Usage: nebra build [--no-clean] [nebra.toml] [files...]");
        if (await ReportErrorsAsync([.. sources.Errors, .. unknown])) return 1;
        if (!TryLoadConfigOf(sources, out var config)) return 1;

        return sources.Files.Count > 0
            ? await RunBuildFilesAsync(sources, config)
            : await CompileProjectAsync(config, runScripts: true, cleanOutput: sources.Others.Count == 0);
    }

    /// <summary>Prints <paramref name="errors"/> and returns whether there are any.</summary>
    private static async Task<bool> ReportErrorsAsync(IReadOnlyCollection<string> errors)
    {
        foreach (var error in errors) await Console.Error.WriteLineAsync($"error: {error}");
        return errors.Count > 0;
    }

    /// <summary>
    /// Loads the configuration <paramref name="sources"/> are compiled with. Source files that
    /// belong to no project are compiled with the defaults, wherever nebra was started.
    /// </summary>
    private static bool TryLoadConfigOf(SourceArguments sources, out Config config)
    {
        if (sources.Files.Count == 0 || sources.ConfigPath != null)
            return TryLoadProjectConfig(sources.ConfigPath ?? Path.Combine(Environment.CurrentDirectory, ProjectDirectory.ConfigFileName), out config);

        config = new Config();
        return true;
    }

    /// <summary>
    /// Loads the project's <c>nebra.toml</c>, or the defaults when there is none. A file that
    /// cannot be read, such as one naming an unknown target, has already been reported and stops
    /// the command rather than letting it run on defaults the project never asked for.
    /// </summary>
    private static bool TryLoadProjectConfig(string configPath, out Config config)
    {
        if (!File.Exists(configPath))
        {
            config = new Config();
            return true;
        }

        config = Config.LoadFromFile(configPath)!;
        return config != null;
    }

    /// <summary>
    /// Compiles the current project (every <c>*.neb</c> file under <c>config.Source</c>)
    /// and writes the generated Lua to <c>config.Output</c>. Shared by <c>nebra build</c>
    /// (with pre/post-build scripts) and <c>nebra watch</c> (scripts skipped — a watch loop
    /// should only recompile, not re-run side-effecting build hooks on every save).
    /// </summary>
    private static async Task CleanOutputAsync(Config config, DateTime buildStart)
    {
        var refusal = OutputCleaner.Clean(config, Environment.CurrentDirectory, buildStart);
        if (refusal != null)
        {
            await Console.Error.WriteLineAsync($"Warning: not clearing the output directory '{config.Output}': {refusal}.");
        }
    }

    private static async Task<int> CompileProjectAsync(Config config, bool runScripts, bool cleanOutput = false, IEnumerable<string>? removedSources = null)
    {
        var buildStart = DateTime.UtcNow;

        if (config.TypesOnly)
        {
            return await CheckTypesOnlyProjectAsync(config);
        }

        var srcDir = Path.Combine(Environment.CurrentDirectory, config.Source);
        if (!Directory.Exists(srcDir))
        {
            await Console.Error.WriteLineAsync($"Source directory '{config.Source}' not found.");
            return 1;
        }

        var outDir = Path.Combine(Environment.CurrentDirectory, config.Output);

        if (runScripts && !RunScripts(config.Scripts.PreBuild, "pre-build"))
            return 1;

        var sourceFiles = ProjectFiles.Files(srcDir, "*.neb")
            .Where(f => !f.EndsWith(".d.neb", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (sourceFiles.Length == 0)
        {
            var hasDecls = ProjectFiles.Files(srcDir, "*.d.neb").Any();
            if (hasDecls)
            {
                await Console.Error.WriteLineAsync(
                    $"No .neb files found in '{config.Source}', only declarations. " +
                    "Set `types_only = true` in nebra.toml if this is a types-only package.");
            }
            else
            {
                await Console.Error.WriteLineAsync($"No .neb files found in '{config.Source}'.");
            }
            return 1;
        }

        var compiler = new NebraCompiler { Config = config };
        foreach (var file in sourceFiles)
            compiler.AddSource(file);

        var success = compiler.Compile();
        await PrintDiagnosticsAsync(compiler);
        if (!success)
        {
            await Console.Error.WriteLineAsync("Build FAILED.");
            return 1;
        }

        if (runScripts && await ReportErrorsAsync(AssetCopier.Problems(config, Environment.CurrentDirectory, outDir)))
        {
            await Console.Error.WriteLineAsync("Build FAILED.");
            return 1;
        }

        if (cleanOutput) await CleanOutputAsync(config, buildStart);
        OutputCleaner.RemoveOutputOf(removedSources ?? [], outDir);

        Directory.CreateDirectory(outDir);
        await WriteOutputFilesAsync(compiler, srcDir, outDir, config);

        Console.WriteLine($"Build SUCCESS — {sourceFiles.Length} file(s) compiled to '{config.Output}/'.");

        if (runScripts && !await WriteConfiguredDocsAsync(config)) return 1;

        if (runScripts && !RunScripts(config.Scripts.PostBuild, "post-build"))
            return 1;

        return 0;
    }

    /// <summary>
    /// Type-checks a types-only package. Such a package emits no Lua, but its declarations still
    /// have to resolve: without this the errors stayed invisible until a consumer hit them, and a
    /// package could publish declarations naming types that do not exist.
    /// </summary>
    private static async Task<int> CheckTypesOnlyProjectAsync(Config config)
    {
        var srcDir = Path.Combine(Environment.CurrentDirectory, config.Source);
        if (!Directory.Exists(srcDir))
        {
            await Console.Error.WriteLineAsync($"Source directory '{config.Source}' not found.");
            return 1;
        }

        var declarationFiles = ProjectFiles.Files(srcDir, "*.d.neb").ToArray();

        if (declarationFiles.Length == 0)
        {
            await Console.Error.WriteLineAsync($"No .d.neb files found in '{config.Source}'.");
            return 1;
        }

        var compiler = new NebraCompiler { Config = config };
        foreach (var file in declarationFiles)
            compiler.AddSource(file);

        var checkedTypes = compiler.Compile();
        await PrintDiagnosticsAsync(compiler);
        if (!checkedTypes)
        {
            await Console.Error.WriteLineAsync("Check FAILED.");
            return 1;
        }

        Console.WriteLine($"Types-only project — {declarationFiles.Length} declaration file(s) checked.");
        return await WriteConfiguredDocsAsync(config) ? 0 : 1;
    }

    /// <summary>Writes the docs next to the output of a build when <c>generate_docs</c> asks for them.</summary>
    private static async Task<bool> WriteConfiguredDocsAsync(Config config)
    {
        return !config.GenerateDocs || await WriteDocsAsync(config, Path.Combine(config.Output, "docs"));
    }

    /// <summary>
    /// Watches <c>config.Source</c> recursively and recompiles the project whenever a
    /// <c>*.neb</c> file changes (debounced). Runs until the user presses Ctrl+C.
    /// </summary>
    private static async Task<int> RunWatchAsync(string[] args)
    {
        var debounceMs = 300;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--debounce" && i + 1 < args.Length && int.TryParse(args[i + 1], out var ms) && ms >= 0)
            {
                debounceMs = ms;
                i++;
            }
            else
            {
                await Console.Error.WriteLineAsync($"error: unexpected argument '{args[i]}'. Usage: nebra watch [--debounce <ms>]");
                return 1;
            }
        }

        var configPath = Path.Combine(Environment.CurrentDirectory, "nebra.toml");
        if (!File.Exists(configPath))
        {
            await Console.Error.WriteLineAsync("error: nebra.toml not found in the current directory or above it. Run 'nebra init' first.");
            return 1;
        }

        if (!TryLoadProjectConfig(configPath, out var initialConfig)) return 1;
        if (initialConfig.TypesOnly)
        {
            Console.WriteLine("Types-only project — nothing to watch.");
            return 0;
        }

        var srcDir = Path.Combine(Environment.CurrentDirectory, initialConfig.Source);
        if (!Directory.Exists(srcDir))
        {
            await Console.Error.WriteLineAsync($"Source directory '{initialConfig.Source}' not found.");
            return 1;
        }

        var snapshot = new SourceSnapshot(srcDir);
        var removedSources = new HashSet<string>();

        async Task RebuildAsync(string reason)
        {
            var stamp = DateTime.Now.ToString("HH:mm:ss");
            Console.WriteLine($"\n[{stamp}] {reason} — rebuilding…");
            try
            {
                if (TryLoadProjectConfig(configPath, out var config))
                    await CompileProjectAsync(config, runScripts: false, removedSources: removedSources.Where(path => !File.Exists(Path.Combine(srcDir, path))));
            }
            catch (Exception ex)
            {
                await Console.Error.WriteLineAsync($"Build FAILED: {ex.Message}");
            }
            Console.WriteLine("Watching for changes… (Ctrl+C to stop)");
        }

        async Task RebuildWhenChangedAsync()
        {
            var current = new SourceSnapshot(srcDir);
            if (current.ChangesSince(snapshot) is not { } changes) return;

            removedSources.UnionWith(current.RemovedSince(snapshot));
            snapshot = current;
            await RebuildAsync(changes);
        }

        Console.WriteLine($"nebra watch — watching '{initialConfig.Source}/' for *.neb changes.");
        await RebuildAsync("initial build");

        using var debouncer = new Debouncer(TimeSpan.FromMilliseconds(debounceMs), RebuildWhenChangedAsync);
        using var watcher = new FileSystemWatcher(srcDir)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName |
                           NotifyFilters.DirectoryName | NotifyFilters.Size,
        };

        watcher.Changed += (_, _) => debouncer.Trigger();
        watcher.Created += (_, _) => debouncer.Trigger();
        watcher.Deleted += (_, _) => debouncer.Trigger();
        watcher.Renamed += (_, _) => debouncer.Trigger();
        watcher.Error += (_, e) =>
        {
            Console.Error.WriteLine($"watch error: {e.GetException().Message}");
            debouncer.Trigger();
        };
        watcher.EnableRaisingEvents = true;
        debouncer.Trigger();

        // RunContinuationsAsynchronously: TrySetResult is invoked from a POSIX signal
        // handler thread, and we must not run the (disposing) continuation inline there.
        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            stop.TrySetResult();
        };
        Console.CancelKeyPress += onCancel;

        // Console.CancelKeyPress alone is unreliable when stdout is redirected or the
        // process has no controlling terminal (CI, `nebra watch > log &`). Register the
        // POSIX signals directly so Ctrl+C / SIGTERM always stop the loop cleanly.
        var signals = new List<PosixSignalRegistration>();
        if (!OperatingSystem.IsWindows())
        {
            foreach (var sig in new[] { PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGQUIT })
            {
                signals.Add(PosixSignalRegistration.Create(sig, ctx =>
                {
                    ctx.Cancel = true;
                    stop.TrySetResult();
                }));
            }
        }

        try
        {
            await stop.Task;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
            foreach (var reg in signals) reg.Dispose();
        }

        Console.WriteLine("\nnebra watch stopped.");
        return 0;
    }

    /// <summary>
    /// Collapses a burst of file-system events into a single action that fires once the
    /// stream goes quiet for <c>delay</c>. Re-entrancy safe: events that arrive while the
    /// action is running schedule exactly one more run afterwards.
    /// </summary>
    private sealed class Debouncer(TimeSpan delay, Func<Task> action) : IDisposable
    {
        private readonly Lock _gate = new();
        private Timer? _timer;
        private bool _running;
        private bool _isPending;

        public void Trigger()
        {
            lock (_gate)
            {
                _timer?.Dispose();
                _timer = new Timer(_ => Fire(), null, delay, Timeout.InfiniteTimeSpan);
            }
        }

        private async void Fire()
        {
            lock (_gate)
            {
                _isPending = _running;
                if (_running) return;
                _running = true;
            }

            try
            {
                await action();
            }
            catch (Exception exception)
            {
                await Console.Error.WriteLineAsync($"watch error: {exception.Message}");
            }
            finally
            {
                bool again;
                lock (_gate)
                {
                    _running = false;
                    again = _isPending;
                    _isPending = false;
                }
                if (again) Trigger();
            }
        }

        public void Dispose()
        {
            lock (_gate) _timer?.Dispose();
        }
    }

    /// <summary>
    /// Prints every diagnostic of a compilation, warnings of a successful one included.
    /// </summary>
    private static async Task PrintDiagnosticsAsync(NebraCompiler compiler)
    {
        foreach (var diag in compiler.Diagnostics.Diagnostics)
            await Console.Error.WriteLineAsync(Nebra.Diagnostics.DiagnosticRenderer.Render(diag) + "\n");
    }

    private static async Task<int> RunBuildFilesAsync(SourceArguments sources, Config config)
    {
        var nebraFiles = sources.Files;

        var compiler = new NebraCompiler { Config = config };
        foreach (var file in nebraFiles)
            compiler.AddSource(file);

        var success = compiler.Compile();
        await PrintDiagnosticsAsync(compiler);
        if (!success)
        {
            await Console.Error.WriteLineAsync("Build FAILED.");
            return 1;
        }

        var outDir = Path.Combine(Environment.CurrentDirectory, config.Output);
        if (await ReportErrorsAsync(AssetCopier.Problems(config, Environment.CurrentDirectory, outDir)))
        {
            await Console.Error.WriteLineAsync("Build FAILED.");
            return 1;
        }

        Directory.CreateDirectory(outDir);
        await WriteOutputFilesAsync(compiler, BaseDirectoryOf(compiler, sources, config), outDir, config, declarations: sources.ConfigPath == null);

        Console.WriteLine($"Build SUCCESS — {nebraFiles.Count} file(s) compiled to '{config.Output}/'.");
        return 0;
    }

    /// <summary>
    /// The directory whose layout the output of a build of single files mirrors: the source
    /// directory when all of them lie in it, as in a build of the project, and otherwise the
    /// deepest one they share with the files they import.
    /// </summary>
    private static string BaseDirectoryOf(NebraCompiler compiler, SourceArguments sources, Config config)
    {
        var sourceDirectory = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, config.Source));
        if (sources.ConfigPath != null && sources.Files.All(file => IsUnderDirectory(file, sourceDirectory))) return sourceDirectory;

        var project = sources.ConfigPath == null ? null : Environment.CurrentDirectory;
        var imported = compiler.AllPackages.SelectMany(package => package.Files)
            .Where(file => file is { GeneratedLua: not null, IsDeclarationFile: false } && !string.IsNullOrEmpty(file.Filename))
            .Select(file => Path.GetFullPath(file.Filename!))
            .Where(file => !IsInstalled(file) && (project == null || IsUnderDirectory(file, project)));
        return FindCommonParent([.. sources.Files, .. imported]);
    }

    private static bool IsInstalled(string file)
    {
        return file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Contains(InstalledPackages.ModulesDirName);
    }

    /// <summary>
    /// Where the Lua of <paramref name="file"/> is written; <c>null</c> for a file that is not.
    /// Files pulled in from outside <paramref name="baseDir"/> - a dependency's sources under
    /// <c>nebra_modules/</c>, a path from <c>[code] libs</c> - are compiled into the type universe
    /// but never written: their relative path would escape <paramref name="outDir"/> and land back
    /// in the dependency, overwriting the output that dependency built under its own configuration.
    /// </summary>
    private static string? OutputPathOf(Nebra.IR.PreparsedFile file, string baseDir, string fullBaseDir, string outDir)
    {
        if (file.GeneratedLua == null || file.IsDeclarationFile) return null;
        if (file.Filename != null && !IsUnderDirectory(file.Filename, fullBaseDir)) return null;
        if (file.Filename != null && IsInstalled(Path.GetRelativePath(baseDir, file.Filename))) return null;

        return GeneratedPathOf(file.Filename ?? "output.lua", baseDir, outDir);
    }

    /// <summary>The positions of the files written to <paramref name="outDir"/>, named relative to the working directory.</summary>
    private static SourceLocations SourceLocationsOf(NebraCompiler compiler, string baseDir, string outDir)
    {
        var fullBaseDir = Path.GetFullPath(baseDir);
        var locations = new SourceLocations();
        foreach (var file in compiler.AllPackages.SelectMany(package => package.Files))
        {
            if (file.Filename == null || file.GeneratedLineSources == null) continue;
            if (OutputPathOf(file, baseDir, fullBaseDir, outDir) is not { } outputPath) continue;

            locations.Add(outputPath, Path.GetRelativePath(Environment.CurrentDirectory, file.Filename), file.GeneratedLineSources);
        }

        return locations;
    }

    /// <summary>
    /// Writes the generated Lua of the project's files, the modules they import included, its
    /// declarations unless <paramref name="declarations"/> is <c>false</c>, and its assets.
    /// </summary>
    private static async Task WriteOutputFilesAsync(NebraCompiler compiler, string baseDir, string outDir, Config config, bool declarations = true)
    {
        var fullBaseDir = Path.GetFullPath(baseDir);

        foreach (var pkg in compiler.AllPackages)
        {
            foreach (var file in pkg.Files)
            {
                // A file whose generated chunk is empty is still written: a module holding only
                // types compiles to nothing, and importers emit a `require` for it regardless, so
                // omitting the file turns the import into a load-time failure.
                if (OutputPathOf(file, baseDir, fullBaseDir, outDir) is not { } outputPath) continue;

                var outputFileDir = Path.GetDirectoryName(outputPath);
                if (outputFileDir != null) Directory.CreateDirectory(outputFileDir);

                await File.WriteAllTextAsync(outputPath, file.GeneratedLua);
                if (config.SourceMaps && file.GeneratedLineSources != null && file.Filename != null)
                {
                    await File.WriteAllTextAsync(outputPath + ".map", SourceMapFile.Render(outputPath, file.Filename, file.GeneratedLineSources));
                }
            }
        }

        if (declarations && compiler.Cache.TryGetValue("GeneratedDeclarations", out var declObj) && declObj is string declContent)
        {
            var declPath = Path.Combine(outDir, DeclGenPass.FileNameOf(config));
            await File.WriteAllTextAsync(declPath, declContent);
        }

        foreach (var problem in AssetCopier.Problems(config, Environment.CurrentDirectory, outDir))
        {
            await Console.Error.WriteLineAsync($"warning: {problem}");
        }

        AssetCopier.Copy(config, Environment.CurrentDirectory, outDir);
    }

    /// <summary>
    /// Reports whether <paramref name="path"/> sits inside <paramref name="fullRoot"/>, which is
    /// expected to be an absolute path already.
    /// </summary>
    internal static bool IsUnderDirectory(string path, string fullRoot)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = Path.TrimEndingDirectorySeparator(fullRoot);
        if (full.Equals(root, comparison)) return true;

        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, comparison);
    }

    internal static string FindCommonParent(List<string> paths)
    {
        if (paths.Count == 0) return Environment.CurrentDirectory;
        var dirs = paths.Select(p => Path.GetDirectoryName(p) ?? "").ToList();
        var common = dirs[0];
        foreach (var dir in dirs.Skip(1))
        {
            while (common.Length > 0 && !IsUnderDirectory(dir, common))
            {
                common = Path.GetDirectoryName(common) ?? "";
            }
        }
        return string.IsNullOrEmpty(common) ? Environment.CurrentDirectory : common;
    }

    private static async Task<int> RunExecuteAsync(string[] fileArgs)
    {
        var sources = SourceArguments.Parse(fileArgs, ProjectDirectory.StartedIn);
        if (await ReportErrorsAsync(sources.Errors)) return 1;
        if (!TryLoadConfigOf(sources, out var config)) return 1;

        var nebraFiles = sources.Files.ToList();
        var passThroughArgs = sources.Others.Concat(sources.AfterSeparator).ToList();
        var projectMode = nebraFiles.Count == 0;
        if (projectMode)
        {
            if (config.TypesOnly)
            {
                await Console.Error.WriteLineAsync("error: cannot run a types-only project (no executable code).");
                return 1;
            }

            var srcDir = Path.Combine(Environment.CurrentDirectory, config.Source);
            if (!Directory.Exists(srcDir))
            {
                await Console.Error.WriteLineAsync($"Source directory '{config.Source}' not found.");
                return 1;
            }

            nebraFiles.AddRange(ProjectFiles.Files(srcDir, "*.neb")
                .Where(f => !f.EndsWith(".d.neb", StringComparison.OrdinalIgnoreCase)));

            if (nebraFiles.Count == 0)
            {
                await Console.Error.WriteLineAsync($"No .neb files found in '{config.Source}'.");
                return 1;
            }
        }

        var compiler = new NebraCompiler { Config = config };
        foreach (var file in nebraFiles)
            compiler.AddSource(file);

        var success = compiler.Compile();
        await PrintDiagnosticsAsync(compiler);
        if (!success)
        {
            await Console.Error.WriteLineAsync("Build FAILED.");
            return 1;
        }

        var baseDir = projectMode
            ? Path.Combine(Environment.CurrentDirectory, config.Source)
            : BaseDirectoryOf(compiler, sources, config);

        using var temporary = projectMode ? null : new TemporaryDirectory("nebra-run");
        var outDir = temporary?.Path ?? Path.Combine(Environment.CurrentDirectory, config.Output);

        Directory.CreateDirectory(outDir);
        await WriteOutputFilesAsync(compiler, baseDir, outDir, config);

        string? entryPath;
        if (sources.Files.Count == 1)
        {
            entryPath = GeneratedPathOf(sources.Files[0], baseDir, outDir);
        }
        else if (projectMode && !string.IsNullOrEmpty(config.Entry))
        {
            string rel;
            if (config.Entry.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                rel = config.Entry;
            else if (config.Entry.EndsWith(".neb", StringComparison.OrdinalIgnoreCase))
                rel = config.Entry[..^4] + ".lua";
            else
                rel = config.Entry + ".lua";
            var candidate = Path.Combine(outDir, rel);
            if (File.Exists(candidate)) entryPath = candidate;
            else
            {
                await Console.Error.WriteLineAsync($"nebra run: entry '{config.Entry}' not found in '{outDir}'.");
                return 1;
            }
        }
        else
        {
            entryPath = ResolveDefaultEntry(outDir) ?? (nebraFiles.Count == 1 ? GeneratedPathOf(nebraFiles[0], baseDir, outDir) : null);
            if (entryPath == null)
            {
                await Console.Error.WriteLineAsync(projectMode
                    ? "nebra run: could not determine entry file. Set `entry` in nebra.toml, or add a 'main.neb' / 'index.neb' to your source root."
                    : "nebra run: could not determine which of the files to run. Name one of them 'main.neb', or give only the one to run; what it imports is compiled with it.");
                return 1;
            }
        }

        var modulesDir = Path.Combine(Environment.CurrentDirectory, "nebra_modules");
        string[] packagePath = projectMode ? [outDir, modulesDir] : [outDir, .. ModuleRootsOf(baseDir, outDir, entryPath, config), modulesDir];
        Environment.CurrentDirectory = ProjectDirectory.StartedIn;

        using var runtime = new NebraRuntime { ErrorTranslator = SourceLocationsOf(compiler, baseDir, outDir).Translate };
        runtime.AddPackagePath(packagePath);
        runtime.SetArguments(passThroughArgs);
        if (temporary != null) runtime.BeforeExit(temporary.Delete);

        return runtime.RunFile(entryPath) ? 0 : 1;
    }

    /// <summary>
    /// Where the modules a single file imports are found in <paramref name="outDir"/> when they were
    /// not compiled from the source directory: next to the file, and where the source directory went.
    /// </summary>
    private static IEnumerable<string> ModuleRootsOf(string baseDir, string outDir, string entryPath, Config config)
    {
        yield return Path.GetDirectoryName(entryPath)!;

        var sourceDirectory = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, config.Source));
        if (IsUnderDirectory(sourceDirectory, Path.GetFullPath(baseDir)))
            yield return Path.GetFullPath(Path.Combine(outDir, Path.GetRelativePath(baseDir, sourceDirectory)));
    }

    private static string GeneratedPathOf(string file, string baseDir, string outDir)
    {
        return Path.Combine(outDir, Path.ChangeExtension(Path.GetRelativePath(baseDir, file), ".lua"));
    }

    private static string? ResolveDefaultEntry(string outDir)
    {
        return new[] { "main.lua", "index.lua", "init.lua" }.Select(candidate => Path.Combine(outDir, candidate)).FirstOrDefault(File.Exists);
    }

    private static async Task<int> RunLpsAsync()
    {
        await NebraLanguageServer.RunAsync();
        return 0;
    }

    private static int RunInit()
    {
        var configPath = Path.Combine(Environment.CurrentDirectory, "nebra.toml");
        if (File.Exists(configPath))
        {
            Console.Error.WriteLine("nebra.toml already exists in the current directory.");
            return 1;
        }

        var defaults = new Config();
        var projectName = Path.GetFileName(Environment.CurrentDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(projectName)) projectName = "myproject";
        projectName = projectName.Replace("\\", "\\\\").Replace("\"", "\\\"");

        var toml = $"""
            name = "{projectName}"
            version = "0.1.0"
            target = "5.4"

            """;
        File.WriteAllText(configPath, toml);

        Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, defaults.Source));
        Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, defaults.Output));

        GitIgnore.Add(Environment.CurrentDirectory, defaults.Output, InstalledPackages.ModulesDirName);

        Console.WriteLine("Initialized Nebra project:");
        Console.WriteLine($"  nebra.toml");
        Console.WriteLine($"  {defaults.Source}/");
        Console.WriteLine($"  {defaults.Output}/");
        Console.WriteLine($"  .gitignore");
        return 0;
    }

    private static int RunVersion()
    {
        Console.WriteLine($"nebra {GetNebraVersion()}");
        return 0;
    }

    internal static string GetNebraVersion()
    {
        var asm = Assembly.GetExecutingAssembly();
        var informational = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+');
            return plus >= 0 ? informational[..plus] : informational;
        }
        return asm.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    private static async Task<int> RunDocsAsync(string[] args)
    {
        var outDir = "docs";
        var emitHtml = true;
        var emitMarkdown = true;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--out" when i + 1 < args.Length && !args[i + 1].StartsWith('-'):
                    outDir = args[++i];
                    break;
                case "--out":
                    await Console.Error.WriteLineAsync("error: --out expects a directory.");
                    return 1;
                case "--no-html":
                    emitHtml = false;
                    break;
                case "--no-md":
                    emitMarkdown = false;
                    break;
                default:
                    await Console.Error.WriteLineAsync($"error: unexpected argument '{args[i]}'. Usage: nebra docs [--out <dir>] [--no-html] [--no-md]");
                    return 1;
            }
        }

        if (!emitHtml && !emitMarkdown)
        {
            await Console.Error.WriteLineAsync("error: nothing to emit (both --no-md and --no-html given).");
            return 1;
        }

        var configPath = Path.Combine(Environment.CurrentDirectory, "nebra.toml");
        if (!TryLoadProjectConfig(configPath, out var config)) return 1;

        return await WriteDocsAsync(config, outDir, emitMarkdown, emitHtml) ? 0 : 1;
    }

    /// <summary>
    /// Documents the current project in <paramref name="outDir"/>. Returns whether that worked;
    /// a project with errors or without sources is not documented.
    /// </summary>
    private static async Task<bool> WriteDocsAsync(Config config, string outDir, bool emitMarkdown = true, bool emitHtml = true)
    {
        var projectRoot = Environment.CurrentDirectory;
        var sourceDirectory = Path.Combine(projectRoot, config.Source);
        if (!Directory.Exists(sourceDirectory))
        {
            await Console.Error.WriteLineAsync($"error: source directory '{config.Source}' not found.");
            return false;
        }

        if (Doc.DocSiteBuilder.SourceFiles(config, sourceDirectory).Count == 0)
        {
            await Console.Error.WriteLineAsync($"error: no {(config.TypesOnly ? ".d.neb" : ".neb")} files found in '{config.Source}'.");
            return false;
        }

        var site = Doc.DocSiteBuilder.Build(config, projectRoot, out var diagnostics);
        if (site == null)
        {
            foreach (var error in diagnostics.Where(diagnostic => diagnostic.Level == Diagnostics.DiagnosticLevel.Error))
                await Console.Error.WriteLineAsync(Diagnostics.DiagnosticRenderer.Render(error) + "\n");
            await Console.Error.WriteLineAsync("error: the project has errors, no docs were generated.");
            return false;
        }

        var fullOut = Path.Combine(projectRoot, outDir);
        if (emitMarkdown) new Doc.MarkdownDocRenderer().WriteTo(site, fullOut);
        if (emitHtml) new Doc.HtmlDocRenderer().WriteTo(site, fullOut);

        Console.WriteLine($"Generated docs for {site.Modules.Count} module(s) in '{outDir}'.");
        return true;
    }

    private static async Task<int> RunTestAsync(string[] args)
    {
        string? filter = null;
        var quiet = false;
        var explicitFiles = new List<string>();

        foreach (var a in args)
        {
            switch (a)
            {
                case "--quiet":
                case "-q":
                    quiet = true;
                    break;
                default:
                    if (a.StartsWith('-') && a.Length > 1 && !a.Contains(' '))
                    {
                        await Console.Error.WriteLineAsync($"error: unknown flag '{a}'");
                        return 1;
                    }
                    var path = Path.GetFullPath(a);
                    if (File.Exists(path) && path.EndsWith(".neb", StringComparison.OrdinalIgnoreCase)
                        && !path.EndsWith(".d.neb", StringComparison.OrdinalIgnoreCase))
                        explicitFiles.Add(path);
                    else if (filter == null)
                        filter = a;
                    else
                    {
                        await Console.Error.WriteLineAsync($"error: unexpected argument '{a}'");
                        return 1;
                    }
                    break;
            }
        }

        var configPath = Path.Combine(Environment.CurrentDirectory, "nebra.toml");
        if (!TryLoadProjectConfig(configPath, out var config)) return 1;
        quiet = quiet || config.Test.Quiet;

        if (config.TypesOnly && explicitFiles.Count == 0)
        {
            Console.WriteLine("Types-only project — no tests to run.");
            return 0;
        }

        var srcDir = Path.Combine(Environment.CurrentDirectory, config.Source);
        var sourceFiles = Directory.Exists(srcDir)
            ? ProjectFiles.Files(srcDir, "*.neb")
                .Where(f => !f.EndsWith(".d.neb", StringComparison.OrdinalIgnoreCase))
                .ToList()
            : [];

        var testFiles = explicitFiles.Count > 0
            ? explicitFiles
            : DiscoverTestFiles(config, sourceFiles);

        if (testFiles.Count == 0)
        {
            await Console.Error.WriteLineAsync(
                $"nebra test: no test files found. Searched dirs: {string.Join(", ", config.Test.Dirs)}; " +
                $"patterns: {string.Join(", ", config.Test.Patterns)}.");
            return 1;
        }

        var allNebraFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in sourceFiles) allNebraFiles.Add(f);
        foreach (var f in testFiles) allNebraFiles.Add(f);

        var compiler = new NebraCompiler { Config = config };
        foreach (var file in allNebraFiles) compiler.AddSource(file);

        var success = compiler.Compile();
        await PrintDiagnosticsAsync(compiler);
        if (!success)
        {
            await Console.Error.WriteLineAsync("nebra test: compilation FAILED.");
            return 1;
        }

        using var temporary = new TemporaryDirectory("nebra-test");
        var outDir = temporary.Path;
        var baseDir = FindCommonParent([.. allNebraFiles]);
        await WriteOutputFilesAsync(compiler, baseDir, outDir, config);

        var compiledPaths = new List<(string Lua, string Source)>();
        foreach (var nebraPath in testFiles)
        {
            var rel = Path.GetRelativePath(baseDir, nebraPath);
            var luaPath = Path.Combine(outDir, Path.ChangeExtension(rel, ".lua"));
            if (!File.Exists(luaPath))
            {
                await Console.Error.WriteLineAsync($"nebra test: compiled output missing for {nebraPath}");
                return 1;
            }

            compiledPaths.Add((luaPath, Path.GetRelativePath(Environment.CurrentDirectory, nebraPath).Replace('\\', '/')));
        }

        using var runtime = new NebraRuntime { Command = "nebra test", ErrorTranslator = SourceLocationsOf(compiler, baseDir, outDir).Translate };
        runtime.AddPackagePath(TestPackageRoots(config, baseDir, outDir));
        var modulesDir = Path.Combine(Environment.CurrentDirectory, "nebra_modules");
        if (Directory.Exists(modulesDir)) runtime.AddPackagePath(modulesDir);
        runtime.SetArguments([]);

        if (!runtime.RegisterEmbeddedModule("nebra:test", typeof(Program).Assembly, "test_runtime.lua"))
        {
            await Console.Error.WriteLineAsync("nebra test: failed to register nebra:test runtime module.");
            return 1;
        }

        var succeeded = false;
        Nebra.Runtime.Bindings.NebraBindings.SetGlobal(runtime, "__nebra_finish", new Action<bool>(result => succeeded = result));
        runtime.ExposeErrorText("__nebra_error_text");
        return runtime.RunChunk(BuildTestRunnerScript(compiledPaths, filter, quiet), "<nebra-test-runner>") && succeeded ? 0 : 1;
    }

    /// <summary>
    /// Where the compiled modules a test imports are looked up: beneath the source directory, as in
    /// the project itself, beneath the directory everything was compiled to, and beneath the
    /// directories of the tests.
    /// </summary>
    private static string[] TestPackageRoots(Config config, string baseDir, string outDir)
    {
        return new[] { config.Source }.Concat(config.Test.Dirs)
            .Select(directory => Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, directory)))
            .Where(directory => IsUnderDirectory(directory, Path.GetFullPath(baseDir)))
            .Select(directory => Path.GetFullPath(Path.Combine(outDir, Path.GetRelativePath(baseDir, directory))))
            .Append(outDir)
            .Distinct()
            .ToArray();
    }

    internal static List<string> DiscoverTestFiles(Config config, IEnumerable<string> sourceFiles)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var f in sourceFiles)
        {
            var name = Path.GetFileName(f);
            foreach (var pattern in config.Test.Patterns)
            {
                if (name.EndsWith(pattern, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(f);
                    break;
                }
            }
        }

        foreach (var dir in config.Test.Dirs)
        {
            var fullDir = Path.IsPathRooted(dir)
                ? dir
                : Path.Combine(Environment.CurrentDirectory, dir);
            if (!Directory.Exists(fullDir)) continue;

            foreach (var file in TestDirectoryFiles(fullDir))
            {
                result.Add(Path.GetFullPath(file));
            }
        }

        return result.OrderBy(f => f, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The test sources in <paramref name="testDirectory"/>. A directory beneath it holding its own
    /// <c>nebra.toml</c> is a separate project, such as a fixture built on its own, so its files
    /// are not tests of this one.
    /// </summary>
    private static IEnumerable<string> TestDirectoryFiles(string testDirectory)
    {
        var nestedProjects = ProjectFiles.Directories(testDirectory)
            .Where(directory => directory != testDirectory && File.Exists(Path.Combine(directory, "nebra.toml")))
            .Select(directory => directory + Path.DirectorySeparatorChar)
            .ToList();

        return ProjectFiles.Files(testDirectory, "*.neb")
            .Where(file => !file.EndsWith(".d.neb", StringComparison.OrdinalIgnoreCase))
            .Where(file => !nestedProjects.Any(project => file.StartsWith(project, StringComparison.Ordinal)));
    }

    private static string BuildTestRunnerScript(List<(string Lua, string Source)> compiledFiles, string? filter, bool quiet)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("local _T, _finish = require(\"nebra:test\"), __nebra_finish");
        sb.AppendLine($"_T.__start({{ errorText = __nebra_error_text, quiet = {(quiet ? "true" : "false")}, filter = {EscapeLuaString(filter ?? "")} }})");
        sb.AppendLine("__nebra_finish, __nebra_error_text = nil, nil");

        foreach (var (lua, source) in compiledFiles)
        {
            sb.AppendLine($"_T.__run_file({EscapeLuaString(lua)}, {EscapeLuaString(source)})");
        }

        sb.AppendLine("_finish(_T.__summary())");
        return sb.ToString();
    }

    private static string EscapeLuaString(string s)
    {
        return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";
    }

    #region nebra repl

    private static async Task<int> RunReplAsync(string[] args)
    {
        if (args.Length > 0)
        {
            await Console.Error.WriteLineAsync($"error: unknown argument '{args[0]}'. 'nebra repl' takes none.");
            return 1;
        }

        var configPath = Path.Combine(Environment.CurrentDirectory, "nebra.toml");
        if (!TryLoadProjectConfig(configPath, out var config)) return 1;

        var useColor = Environment.GetEnvironmentVariable("NO_COLOR") == null && !Console.IsOutputRedirected;
        new Repl.ReplConsole(config, Console.In, Console.Out, Console.Error, useColor).Run();
        return 0;
    }

    #endregion

    #region nebra compile

    private static async Task<int> RunCompileAsync(string[] args)
    {
        string? outPath = null;
        string? appName = null;
        string? targetRid = null;
        var aot = false;
        var keepBuild = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--out":
                    if (i + 1 >= args.Length) { await Console.Error.WriteLineAsync("error: --out needs a path"); return 1; }
                    outPath = args[++i]; break;
                case "--name":
                    if (i + 1 >= args.Length) { await Console.Error.WriteLineAsync("error: --name needs a value"); return 1; }
                    appName = args[++i]; break;
                case "--target":
                    if (i + 1 >= args.Length) { await Console.Error.WriteLineAsync("error: --target needs a RID"); return 1; }
                    targetRid = args[++i]; break;
                case "--aot": aot = true; break;
                case "--keep-build": keepBuild = true; break;
                default:
                    await Console.Error.WriteLineAsync($"error: unknown arg '{args[i]}'");
                    return 1;
            }
        }

        if (outPath != null && (Directory.Exists(outPath) || Path.EndsInDirectorySeparator(outPath)))
        {
            await Console.Error.WriteLineAsync($"error: --out needs the path of a file, but '{outPath}' is a directory.");
            return 1;
        }

        if (!await DetectDotnetSdkAsync())
        {
            await Console.Error.WriteLineAsync("error: dotnet SDK not found in PATH. Install .NET 10+ to compile Nebra binaries.");
            return 1;
        }

        var configPath = Path.Combine(Environment.CurrentDirectory, "nebra.toml");
        if (!TryLoadProjectConfig(configPath, out var config)) return 1;

        if (config.TypesOnly)
        {
            await Console.Error.WriteLineAsync("error: cannot bundle a types-only project (no executable code).");
            return 1;
        }

        var srcDir = Path.Combine(Environment.CurrentDirectory, config.Source);
        if (!Directory.Exists(srcDir))
        {
            await Console.Error.WriteLineAsync($"error: source directory '{config.Source}' not found.");
            return 1;
        }

        var sourceFiles = ProjectFiles.Files(srcDir, "*.neb")
            .Where(f => !f.EndsWith(".d.neb", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (sourceFiles.Length == 0)
        {
            await Console.Error.WriteLineAsync($"error: no .neb files in '{config.Source}'.");
            return 1;
        }

        Console.WriteLine($"[1/5] Compiling {sourceFiles.Length} Nebra file(s)...");
        var compiler = new NebraCompiler { Config = config };
        foreach (var f in sourceFiles) compiler.AddSource(f);
        var compiled = compiler.Compile();
        await PrintDiagnosticsAsync(compiler);
        if (!compiled)
        {
            return 1;
        }

        var nativeIssues = DetectNativeDeps();
        if (nativeIssues.Count > 0)
        {
            await Console.Error.WriteLineAsync("error: standalone binary cannot bundle native modules:");
            foreach (var p in nativeIssues) await Console.Error.WriteLineAsync($"  • {p}");
            await Console.Error.WriteLineAsync("Remove the offending package or use 'nebra run' instead.");
            return 1;
        }

        targetRid ??= BinaryBuilder.CurrentTarget;
        if (targetRid != BinaryBuilder.CurrentTarget)
        {
            await Console.Error.WriteLineAsync(
                $"warning: --target {targetRid} is requested but cross-compile from " +
                $"{BinaryBuilder.CurrentTarget} may need additional .NET workloads.");
        }

        var runtimeLibrary = ResolveNebraRuntimePath();
        if (runtimeLibrary == null)
        {
            await Console.Error.WriteLineAsync(
                "error: cannot locate Nebra.Runtime.dll next to the running nebra binary. " +
                "If running from source, build the solution first ('dotnet build Nebra.sln'). " +
                "If running a published binary, make sure the archive was fully extracted.");
            return 1;
        }

        var workingDirectory = Directory.CreateTempSubdirectory("nebra-compile-").FullName;
        try
        {
            var builder = new BinaryBuilder(workingDirectory);
            await WriteOutputFilesAsync(compiler, srcDir, builder.OutputDirectory, config);
            var entry = builder.FindEntry(config);
            if (entry == null)
            {
                await Console.Error.WriteLineAsync(string.IsNullOrEmpty(config.Entry)
                    ? $"error: cannot determine entry. Set `entry` in nebra.toml or add a main.neb or index.neb to '{config.Source}'."
                    : $"error: entry '{config.Entry}' not found in '{config.Source}'.");
                return 1;
            }

            var name = SanitizeAppName(appName ?? (string.IsNullOrEmpty(config.Name) ? Path.GetFileNameWithoutExtension(entry) : config.Name));
            var options = new BinaryOptions(name, targetRid, aot);
            var target = Path.GetFullPath(outPath ?? options.FileName);
            if (outPath == null && Directory.Exists(target))
            {
                await Console.Error.WriteLineAsync($"error: cannot write the binary to '{options.FileName}', which is a directory. Choose another path with --out.");
                return 1;
            }

            Console.WriteLine($"[2/5] Bundle target: {options.FileName} for {targetRid}{(aot ? " (AOT - experimental)" : "")}");
            var files = builder.CollectFiles(Path.Combine(Environment.CurrentDirectory, "nebra_modules"), GeneratedFrom(compiler, srcDir, builder.OutputDirectory));

            Console.WriteLine($"[3/5] Bundling {files.Count} module(s) and publishing (this may take a while)...");
            var published = await builder.PublishAsync(options, runtimeLibrary, entry, files);
            if (published == null)
            {
                await Console.Error.WriteLineAsync("error: dotnet publish failed.");
                return 1;
            }

            Console.WriteLine("[4/5] Copying binary to output path...");
            var targetDirectory = Path.GetDirectoryName(target)!;
            Directory.CreateDirectory(targetDirectory);
            File.Copy(published[0], target, overwrite: true);
            foreach (var library in published.Skip(1))
            {
                File.Copy(library, Path.Combine(targetDirectory, Path.GetFileName(library)), overwrite: true);
                Console.WriteLine($"      {Path.GetFileName(library)} has to stay next to the binary.");
            }

            Console.WriteLine($"[5/5] Done - {options.FileName} ({new FileInfo(target).Length / 1024.0 / 1024.0:0.0} MB) -> {target}");
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync($"error: {exception.Message}");
            return 1;
        }
        finally
        {
            if (keepBuild) Console.WriteLine($"keep-build: temp dir retained at {workingDirectory}");
            else Directory.Delete(workingDirectory, recursive: true);
        }
    }

    /// <summary>Finds the source a file in <paramref name="outDir"/> was generated from, with the source line of each of its lines.</summary>
    private static Func<string, (string Source, int[] Lines)?> GeneratedFrom(NebraCompiler compiler, string srcDir, string outDir)
    {
        var sources = compiler.Packages.Values.SelectMany(package => package.Files)
            .Where(file => file.Filename != null && file.GeneratedLineSources != null)
            .Select(file => (Output: OutputPathOf(file, srcDir, Path.GetFullPath(srcDir), outDir), File: file))
            .Where(entry => entry.Output != null)
            .ToDictionary(entry => entry.Output!, entry => (Path.GetRelativePath(Environment.CurrentDirectory, entry.File.Filename!).Replace('\\', '/'), entry.File.GeneratedLineSources!));
        return path => sources.TryGetValue(path, out var source) ? source : null;
    }

    /// <summary>
    /// Locates the Nebra.Runtime.dll that ships alongside the running <c>nebra</c>
    /// binary. <see cref="System.Reflection.Assembly.Location"/> returns an empty
    /// string when the assembly is embedded in a SingleFile bundle (warning
    /// IL3000), so we fall back to <see cref="AppContext.BaseDirectory"/> - which
    /// in self-extracting SingleFile mode is the directory where all assemblies
    /// have been extracted to disk on first launch.
    /// </summary>
    private static string? ResolveNebraRuntimePath()
    {
        var direct = typeof(NebraRuntime).Assembly.Location;
        if (!string.IsNullOrEmpty(direct) && File.Exists(direct)) return direct;

        var beside = Path.Combine(AppContext.BaseDirectory, "Nebra.Runtime.dll");
        if (File.Exists(beside)) return beside;

        return null;
    }

    private static async Task<bool> DetectDotnetSdkAsync()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = "--version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            await p.WaitForExitAsync();
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static List<string> DetectNativeDeps()
    {
        var hits = new List<string>();
        var dir = Path.Combine(Environment.CurrentDirectory, "nebra_modules");
        if (!Directory.Exists(dir)) return hits;
        foreach (var p in Directory.GetDirectories(dir).SelectMany(pkgDir => InstalledPackages.EnumerateFilesSafely(pkgDir, "*.*")))
        {
            var ext = Path.GetExtension(p).ToLowerInvariant();
            if (ext is ".so" or ".dll" or ".dylib") hits.Add(p);
        }
        return hits;
    }

    private static string SanitizeAppName(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name)
        {
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(c);
            else sb.Append('_');
        }
        var r = sb.ToString();
        if (r.Length == 0 || char.IsDigit(r[0])) r = "app_" + r;
        return r;
    }

    #endregion

    private const string AllowScripts = "--allow-scripts";

    /// <summary>
    /// Loads the <c>nebra.toml</c> of a command that is of no use without one. That there is none
    /// is reported here, that it cannot be read has been already.
    /// </summary>
    private static bool TryLoadExistingProjectConfig(out Config config)
    {
        var configPath = Path.Combine(Environment.CurrentDirectory, ProjectDirectory.ConfigFileName);
        if (File.Exists(configPath)) return TryLoadProjectConfig(configPath, out config);

        Console.Error.WriteLine("error: nebra.toml not found in the current directory or above it. Run 'nebra init' first.");
        config = new Config();
        return false;
    }

    private static HashSet<string> AllowedScriptPackages(CommandArguments arguments)
    {
        var names = arguments.Value(AllowScripts) ?? "";
        return names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
    }

    private static async Task<int> RunInstallAsync(string[] args)
    {
        var arguments = CommandArguments.Read(args, new CommandSyntax("nebra install [--frozen] [--offline] [--no-dev] [--no-cache] [--allow-scripts[=<name>,...]]")
        {
            Switches = ["--frozen", "--offline", "--no-dev", "--production", "--no-cache", AllowScripts],
            SwitchesWithList = [AllowScripts],
        });
        if (arguments == null || !TryLoadExistingProjectConfig(out var config)) return 1;

        var installer = new Installer();
        return await installer.InstallAsync(config, Environment.CurrentDirectory, new InstallOptions
        {
            Frozen = arguments.Has("--frozen"),
            Offline = arguments.Has("--offline"),
            IncludeDev = !arguments.Has("--no-dev") && !arguments.Has("--production"),
            NoRegistryCache = arguments.Has("--no-cache"),
            AllowAllScripts = arguments.Has(AllowScripts) || config.Install.AllowScripts,
            AllowedScriptPackages = AllowedScriptPackages(arguments),
        });
    }

    private static async Task<int> RunCreateAsync(string[] args)
    {
        var arguments = CommandArguments.Read(args, new CommandSyntax("nebra create <spec_or_url> [dir] [--skip-setup] [--offline] [--no-cache]")
        {
            Switches = ["--skip-setup", "--offline", "--no-cache"],
            LeastPositional = 1,
            MostPositional = 2,
        });
        if (arguments == null) return 1;

        return await new ProjectCreator().CreateAsync(arguments.Positional[0], new CreateOptions
        {
            TargetDirectory = arguments.Positional.ElementAtOrDefault(1),
            SkipSetup = arguments.Has("--skip-setup"),
            NoRegistryCache = arguments.Has("--no-cache"),
            Offline = arguments.Has("--offline"),
        });
    }

    private static async Task<int> RunPublishAsync(string[] args)
    {
        var arguments = CommandArguments.Read(args, new CommandSyntax("nebra publish [--scope <scope>] [--description <text>]")
        {
            Options = ["--scope", "--description"],
        });
        return arguments == null ? 1 : await RegistryPublisher.PublishAsync(arguments.Value("--scope"), arguments.Value("--description"));
    }

    private static async Task<int> RunUnpublishAsync(string[] args)
    {
        var arguments = CommandArguments.Read(args, new CommandSyntax("nebra unpublish [@scope/name] [--scope <scope>]")
        {
            Options = ["--scope"],
            MostPositional = 1,
        });
        return arguments == null ? 1 : await RegistryPublisher.UnpublishAsync(arguments.Positional.FirstOrDefault(), arguments.Value("--scope"));
    }

    private static async Task<int> RunScopeAsync(string[] args)
    {
        var syntax = new CommandSyntax("nebra scope add-owner|remove-owner <scope> <github-user>") { LeastPositional = 3, MostPositional = 3 };
        var arguments = CommandArguments.Read(args, syntax);
        if (arguments == null) return 1;

        if (arguments.Positional[0] is not ("add-owner" or "remove-owner"))
        {
            await Console.Error.WriteLineAsync($"error: unknown subcommand '{arguments.Positional[0]}'.\nUsage: {syntax.Usage}");
            return 1;
        }

        return await RegistryPublisher.ChangeOwnerAsync(arguments.Positional[0] == "add-owner", arguments.Positional[1], arguments.Positional[2]);
    }

    private static async Task<int> RunRegistryAsync(string[] args)
    {
        var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        switch (sub)
        {
            case "refresh":
                await Console.Error.WriteLineAsync("warning: `nebra registry refresh` has moved to `nebra pm refresh-registry`.");
                return await RunPmRefreshRegistry(args.Skip(1).ToArray());
            default:
                await Console.Error.WriteLineAsync("Usage: nebra pm refresh-registry");
                return 1;
        }
    }

    /// <summary>
    /// Package-manager utility subcommands. Currently only <c>prune</c>, which
    /// wipes the on-disk caches so the next <c>install</c> / <c>create</c>
    /// re-fetches from origin. Use <c>nebra pm prune</c> when a package was
    /// republished under the same ref (force-pushed tag, mutable branch) and
    /// the cached snapshot is now stale.
    /// </summary>
    private static async Task<int> RunPmAsync(string[] args)
    {
        var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        return sub switch
        {
            "prune" => RunPmPrune(args.Skip(1).ToArray()),
            "update" => await RunPmUpdate(args.Skip(1).ToArray()),
            "refresh-registry" => await RunPmRefreshRegistry(args.Skip(1).ToArray()),
            _ => RunPmHelp(sub),
        };
    }

    /// <summary>
    /// Prints the <c>pm</c> usage. Bare <c>nebra pm</c> asks for it and succeeds; a subcommand that
    /// does not exist is an error and has to be reported as one, or a typo in a script passes for a
    /// successful run.
    /// </summary>
    private static int RunPmHelp(string subcommand)
    {
        if (!string.IsNullOrEmpty(subcommand))
        {
            Console.Error.WriteLine($"Unknown pm subcommand: {subcommand}");
            Console.Error.WriteLine("Run 'nebra pm' for available subcommands.");
            return 1;
        }

        Console.WriteLine("Usage:");
        Console.WriteLine("  nebra pm prune                  Wipe ALL cached bare clones, snapshots and tmp staging.");
        Console.WriteLine("  nebra pm prune <git-spec>       Wipe the bare clone + every cached snapshot for one repo");
        Console.WriteLine("                                (e.g. `nebra pm prune github:nebra-lang/nanos-world-types`).");
        Console.WriteLine("  nebra pm update                 Re-resolve every dependency against origin and rewrite the lockfile.");
        Console.WriteLine("  nebra pm update <name>          Re-resolve only the named dependency.");
        Console.WriteLine("  nebra pm refresh-registry       Refresh the cached alias registry index.");
        return 0;
    }

    /// <summary>
    /// Installs again without the pinned commits, of every dependency or of the named ones, so
    /// branches and version ranges move to what their repository has now. The lockfile is only
    /// replaced when that succeeds.
    /// </summary>
    private static async Task<int> RunPmUpdate(string[] args)
    {
        var arguments = CommandArguments.Read(args, new CommandSyntax("nebra pm update [<name>...]") { MostPositional = int.MaxValue });
        if (arguments == null || !TryLoadExistingProjectConfig(out var config)) return 1;

        var installer = new Installer();
        return await installer.InstallAsync(config, Environment.CurrentDirectory, new InstallOptions
        {
            AllowAllScripts = config.Install.AllowScripts,
            UpdatedPackages = arguments.Positional.Count == 0 ? null : [.. arguments.Positional],
        });
    }

    private static async Task<int> RunPmRefreshRegistry(string[] args)
    {
        if (CommandArguments.Read(args, new CommandSyntax("nebra pm refresh-registry")) == null) return 1;

        try
        {
            await Registry.RefreshAsync();
            Console.WriteLine($"Registry index refreshed from {Registry.EffectiveUrl()}.");
            return 0;
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync($"error: {ex.Message}");
            return 1;
        }
    }

    private static int RunPmPrune(string[] args)
    {
        if (CommandArguments.Read(args, new CommandSyntax("nebra pm prune [<git-spec>]") { MostPositional = 1 }) == null) return 1;

        if (args.Length == 0)
        {
            return PrunePaths(
                ("git cache",     NebraHome.GitCacheRoot),
                ("package store", NebraHome.StoreRoot),
                ("tmp staging",   NebraHome.TmpRoot));
        }

        PackageSpec spec;
        try { spec = PackageSpec.Parse(args[0]); }
        catch (PackageManagerException ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }

        if (spec.Kind != SpecKind.Git || spec.Host == null || spec.Owner == null || spec.Repo == null)
        {
            Console.Error.WriteLine("error: `nebra pm prune <spec>` requires a git specifier (github:owner/repo, gitlab:..., git+url).");
            return 1;
        }

        var barePath = NebraHome.BareClonePath(spec.Host, spec.Owner, spec.Repo);
        var storeRepoDir = Path.GetDirectoryName(NebraHome.PackagePath(spec.Host, spec.Owner, spec.Repo, "x"))!;
        return PrunePaths(
            ($"bare clone {spec.Host}/{spec.Owner}/{spec.Repo}", barePath),
            ($"snapshots {spec.Host}/{spec.Owner}/{spec.Repo}", storeRepoDir));
    }

    private static int PrunePaths(params (string Label, string Path)[] targets)
    {
        var anyExisted = false;
        foreach (var (label, path) in targets)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            {
                Console.WriteLine($"  {label}: nothing to prune ({path})");
                continue;
            }
            try
            {
                Directory.Delete(path, recursive: true);
                Console.WriteLine($"  {label}: pruned ({path})");
                anyExisted = true;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  {label}: failed to prune {path}: {ex.Message}");
                return 1;
            }
        }

        Console.WriteLine(anyExisted
            ? "Cache pruned. Next install/create will re-fetch from origin."
            : "Nothing to prune.");
        return 0;
    }

    private static async Task<int> RunAddAsync(string[] args)
    {
        var arguments = CommandArguments.Read(args, new CommandSyntax("nebra add <spec> [--dev|--peer] [--no-cache] [--allow-scripts[=<name>,...]]")
        {
            Switches = ["--dev", "--peer", "--no-cache", AllowScripts],
            SwitchesWithList = [AllowScripts],
            LeastPositional = 1,
            MostPositional = 1,
        });
        if (arguments == null || !TryLoadExistingProjectConfig(out var config)) return 1;

        var group = arguments.Has("--peer") ? DependencyGroup.Peer : arguments.Has("--dev") ? DependencyGroup.Dev : DependencyGroup.Runtime;
        var installer = new Installer();
        return await installer.AddAsync(arguments.Positional[0], config, Environment.CurrentDirectory, group, new InstallOptions
        {
            NoRegistryCache = arguments.Has("--no-cache"),
            AllowAllScripts = arguments.Has(AllowScripts) || config.Install.AllowScripts,
            AllowedScriptPackages = AllowedScriptPackages(arguments),
        });
    }

    private static async Task<int> RunRemoveAsync(string[] args)
    {
        var arguments = CommandArguments.Read(args, new CommandSyntax("nebra remove <name>") { LeastPositional = 1, MostPositional = 1 });
        if (arguments == null || !TryLoadExistingProjectConfig(out var config)) return 1;

        var installer = new Installer();
        return await installer.RemoveAsync(arguments.Positional[0], config, Environment.CurrentDirectory, new InstallOptions
        {
            AllowAllScripts = config.Install.AllowScripts,
        });
    }

    private static int RunUnknown(string command)
    {
        Console.Error.WriteLine($"Unknown command: {command}");
        Console.Error.WriteLine("Run 'nebra help' for available commands.");
        return 1;
    }

    private static bool RunScripts(List<string> scripts, string phase)
    {
        return ShellScript.RunAll(scripts, phase, Environment.CurrentDirectory);
    }
}
