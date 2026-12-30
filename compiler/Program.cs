using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Nebra.Compiler;
using Nebra.Configuration;
using Nebra.LPS;
using Nebra.PackageManager;
using Nebra.Runtime;

namespace Nebra;

internal static class Program
{
    private static async Task<int> Main(string[] args)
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
        var arguments = ProjectDirectory.Enter(command, args.Skip(1).ToArray());

        var exit = command switch
        {
            "build" => await RunBuildAsync(arguments),
            "watch" => await RunWatchAsync(arguments),
            "run" => await RunExecuteAsync(arguments),
            "lps" => await RunLpsAsync(),
            "init" => RunInit(arguments),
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
            "help" or "--help" or "-h" => RunHelp(),
            _ => RunUnknown(command)
        };

        if (command is "version" or "help" or "--help" or "-h")
            await Upgrader.MaybeShowUpdateNoticeAsync();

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

    private static async Task<int> CompileProjectAsync(Config config, bool runScripts, bool cleanOutput = false)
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

        Directory.CreateDirectory(outDir);
        await WriteOutputFilesAsync(compiler, srcDir, outDir, config);

        Console.WriteLine($"Build SUCCESS — {sourceFiles.Length} file(s) compiled to '{config.Output}/'.");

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
        return 0;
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

        // A rebuild reloads nebra.toml so config edits (e.g. output path) are picked up,
        // and uses a fresh compiler each time since the compiler accumulates state.
        async Task RebuildAsync(string reason)
        {
            var stamp = DateTime.Now.ToString("HH:mm:ss");
            Console.WriteLine($"\n[{stamp}] {reason} — rebuilding…");
            try
            {
                if (TryLoadProjectConfig(configPath, out var config))
                    await CompileProjectAsync(config, runScripts: false);
            }
            catch (Exception ex)
            {
                await Console.Error.WriteLineAsync($"Build FAILED: {ex.Message}");
            }
            Console.WriteLine("Watching for changes… (Ctrl+C to stop)");
        }

        Console.WriteLine($"nebra watch — watching '{initialConfig.Source}/' for *.neb changes.");
        await RebuildAsync("initial build");

        using var debouncer = new Debouncer(TimeSpan.FromMilliseconds(debounceMs), RebuildAsync);
        using var watcher = new FileSystemWatcher(srcDir)
        {
            IncludeSubdirectories = true,
            Filter = "*.neb",
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName |
                           NotifyFilters.DirectoryName | NotifyFilters.Size,
        };

        void OnChanged(object? _, FileSystemEventArgs e) =>
            debouncer.Trigger($"{Path.GetFileName(e.Name ?? e.FullPath)} {e.ChangeType.ToString().ToLowerInvariant()}");
        void OnRenamed(object? _, RenamedEventArgs e) =>
            debouncer.Trigger($"{Path.GetFileName(e.Name ?? e.FullPath)} renamed");

        watcher.Changed += OnChanged;
        watcher.Created += OnChanged;
        watcher.Deleted += OnChanged;
        watcher.Renamed += OnRenamed;
        watcher.Error += (_, e) =>
            Console.Error.WriteLine($"watch error: {e.GetException().Message}");
        watcher.EnableRaisingEvents = true;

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
    private sealed class Debouncer(TimeSpan delay, Func<string, Task> action) : IDisposable
    {
        private readonly Lock _gate = new();
        private Timer? _timer;
        private bool _running;
        private string? _pendingReason;
        private string? _lastReason;

        public void Trigger(string reason)
        {
            lock (_gate)
            {
                _lastReason = reason;
                _timer?.Dispose();
                _timer = new Timer(_ => Fire(), null, delay, Timeout.InfiniteTimeSpan);
            }
        }

        private async void Fire()
        {
            string reason;
            lock (_gate)
            {
                if (_running)
                {
                    _pendingReason = _lastReason;
                    return;
                }
                _running = true;
                reason = _lastReason ?? "change detected";
            }

            try
            {
                await action(reason);
            }
            catch
            {
                // action is expected to handle its own errors; swallow to keep the
                // timer thread alive across a failed rebuild.
            }
            finally
            {
                string? again;
                lock (_gate)
                {
                    _running = false;
                    again = _pendingReason;
                    _pendingReason = null;
                }
                if (again != null) Trigger(again);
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
            var declName = string.IsNullOrWhiteSpace(config.Name) ? "index" : config.Name[(config.Name.LastIndexOf('/') + 1)..];
            var declPath = Path.Combine(outDir, declName + ".d.neb");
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

        var outDir = projectMode
            ? Path.Combine(Environment.CurrentDirectory, config.Output)
            : Path.Combine(Path.GetTempPath(), "nebra-run-" + Guid.NewGuid().ToString("N")[..8]);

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
        PushCommandLineArgs(runtime, passThroughArgs);

        var ok = runtime.RunFile(entryPath);

        if (!projectMode)
        {
            try { Directory.Delete(outDir, recursive: true); }
            catch { /* best-effort cleanup */ }
        }

        return ok ? 0 : 1;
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

    private static void PushCommandLineArgs(NebraRuntime runtime, List<string> args)
    {
        if (args.Count == 0) return;
        var escaped = string.Join(", ", args.Select(a => "\"" + a.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""));
        runtime.RunChunk($"arg = {{ {escaped} }}", "<nebra-run-args>");
    }

    private static async Task<int> RunLpsAsync()
    {
        await NebraLanguageServer.RunAsync();
        return 0;
    }

    private static int RunInit(string[] args)
    {
        if (CommandArguments.Read(args, new CommandSyntax("nebra init")) == null) return 1;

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

    private static int RunHelp()
    {
        Console.WriteLine("Usage: nebra <command> [args]");
        Console.WriteLine();
        Console.WriteLine("Commands:");
        Console.WriteLine("  build              Compile the project (reads nebra.toml)");
        Console.WriteLine("                     Flags: --no-clean (keep files from earlier builds)");
        Console.WriteLine("  build <files...>   Compile specific .neb files (optional nebra.toml)");
        Console.WriteLine("  watch              Recompile the project whenever a *.neb file changes");
        Console.WriteLine("                     Flags: --debounce <ms> (default 300)");
        Console.WriteLine("  run                Compile and execute the project via embedded Lua");
        Console.WriteLine("  run <files...>     Compile and execute specific .neb files");
        Console.WriteLine("  init               Create a new Nebra project in the current directory");
        Console.WriteLine("  migrate [dir]      Convert a project from the old 'lux' toolchain to Nebra");
        Console.WriteLine("                     Flags: --dry-run, --no-backup");
        Console.WriteLine("  create <spec>      Scaffold a new project from a template (git spec, setup URL, local setup script or directory)");
        Console.WriteLine("                     Flags: [dir], --skip-setup, --offline, --no-cache");
        Console.WriteLine("  install            Install declared dependencies into nebra_modules/");
        Console.WriteLine("  add <spec>         Add a dependency (e.g. github:owner/repo@v1)");
        Console.WriteLine("                     Monorepo: github:owner/repo/path/to/pkg@v1 picks one package");
        Console.WriteLine("                     Flags: --dev, --peer");
        Console.WriteLine("  remove <name>      Remove a declared dependency");
        Console.WriteLine("  pm prune [spec]    Wipe cached bare clones / snapshots so next install re-fetches");
        Console.WriteLine("  pm update [name]   Re-resolve every (or one named) dependency against origin");
        Console.WriteLine("  pm refresh-registry  Refresh the cached alias registry index");
        Console.WriteLine("  docs               Generate documentation site (Markdown + HTML)");
        Console.WriteLine("                     Flags: --out <dir>, --no-html, --no-md");
        Console.WriteLine("  test [filter]      Discover and run unit/integration tests");
        Console.WriteLine("                     Flags: --quiet (suppress per-test ticks)");
        Console.WriteLine("  compile            Bundle the project into a standalone native binary");
        Console.WriteLine("                     Flags: --out <path>, --name <appname>, --target <rid>,");
        Console.WriteLine("                            --aot (experimental), --keep-build");
        Console.WriteLine("  repl               Start an interactive Nebra session (Ctrl+D or :quit to exit)");
        Console.WriteLine("  lps                Start the language server (LSP via stdio)");
        Console.WriteLine("  check              Check whether a newer Nebra release is available");
        Console.WriteLine("  upgrade            Download and install the latest Nebra release");
        Console.WriteLine("                     Flags: --force (reinstall even if already up to date)");
        Console.WriteLine("  login              Log in to GitHub to publish packages (device flow in the browser)");
        Console.WriteLine("  logout             Forget the GitHub login");
        Console.WriteLine("  whoami             Show the GitHub account you are logged in as");
        Console.WriteLine("  publish            Publish the project to the package registry as @scope/name");
        Console.WriteLine("                     Flags: --scope <scope> (default: your GitHub account), --description <text>");
        Console.WriteLine("  unpublish [pkg]    Remove a package from the registry (default: the current project)");
        Console.WriteLine("  scope add-owner <scope> <user>     Let another GitHub account publish to a scope");
        Console.WriteLine("  scope remove-owner <scope> <user>  Take that right away again");
        Console.WriteLine("  use [path]         Forward every nebra call to another build, such as a local");
        Console.WriteLine("                     nebra executable, nebra.dll or its directory; shows the current one");
        Console.WriteLine("  unuse              Go back to the installed version");
        Console.WriteLine("  version            Print the Nebra version");
        Console.WriteLine("  help               Show this help message");
        return 0;
    }

    private static async Task<int> RunDocsAsync(string[] args)
    {
        var outDir = "docs";
        var emitHtml = true;
        var emitMd = true;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--out" when i + 1 < args.Length:
                    outDir = args[++i];
                    break;
                case "--no-html":
                    emitHtml = false;
                    break;
                case "--no-md":
                    emitMd = false;
                    break;
            }
        }

        if (!emitHtml && !emitMd)
        {
            await Console.Error.WriteLineAsync("error: nothing to emit (both --no-md and --no-html given).");
            return 1;
        }

        var configPath = Path.Combine(Environment.CurrentDirectory, "nebra.toml");
        if (!TryLoadProjectConfig(configPath, out var config)) return 1;

        var site = Doc.DocSiteBuilder.Build(config, Environment.CurrentDirectory, out var diagnostics);
        foreach (var d in diagnostics) await Console.Error.WriteLineAsync(d);

        var fullOut = Path.IsPathRooted(outDir) ? outDir : Path.Combine(Environment.CurrentDirectory, outDir);
        Directory.CreateDirectory(fullOut);

        if (emitMd)
        {
            var mdRenderer = new Doc.MarkdownDocRenderer();
            mdRenderer.WriteTo(site, fullOut);
        }

        if (emitHtml)
        {
            var htmlRenderer = new Doc.HtmlDocRenderer();
            htmlRenderer.WriteTo(site, fullOut);
        }

        Console.WriteLine($"Generated docs for {site.Modules.Count} module(s) in '{outDir}'.");
        return 0;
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
                    if (a.StartsWith("--"))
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

        var outDir = Path.Combine(Path.GetTempPath(), "nebra-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(outDir);
        var baseDir = FindCommonParent([.. allNebraFiles]);
        await WriteOutputFilesAsync(compiler, baseDir, outDir, config);

        var compiledPaths = new List<(string Lua, string Source)>();
        foreach (var nebraPath in testFiles)
        {
            var rel = Path.GetRelativePath(baseDir, nebraPath);
            var luaPath = Path.Combine(outDir, Path.ChangeExtension(rel, ".lua"));
            if (File.Exists(luaPath)) compiledPaths.Add((luaPath, Path.GetRelativePath(Environment.CurrentDirectory, nebraPath).Replace('\\', '/')));
            else await Console.Error.WriteLineAsync($"nebra test: compiled output missing for {nebraPath}");
        }

        if (compiledPaths.Count == 0)
        {
            await Console.Error.WriteLineAsync("nebra test: no compiled test files to execute.");
            try { Directory.Delete(outDir, recursive: true); } catch { }
            return 1;
        }

        var locations = SourceLocationsOf(compiler, baseDir, outDir);
        using var runtime = new NebraRuntime { ErrorTranslator = locations.Translate };
        runtime.AddPackagePath(outDir);
        var modulesDir = Path.Combine(Environment.CurrentDirectory, "nebra_modules");
        if (Directory.Exists(modulesDir)) runtime.AddPackagePath(modulesDir);
        Nebra.Runtime.Bindings.NebraBindings.SetGlobal(runtime, "__nebra_locate", new Func<string, string>(locations.Translate));

        if (!runtime.RegisterEmbeddedModule("nebra:test", typeof(Program).Assembly, "test_runtime.lua"))
        {
            await Console.Error.WriteLineAsync("nebra test: failed to register nebra:test runtime module.");
            try { Directory.Delete(outDir, recursive: true); } catch { }
            return 1;
        }

        var runnerScript = BuildTestRunnerScript(compiledPaths, filter, quiet);
        var ok = runtime.RunChunk(runnerScript, "<nebra-test-runner>");

        try { Directory.Delete(outDir, recursive: true); } catch { }
        return ok ? 0 : 1;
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
        sb.AppendLine("local _T = require(\"nebra:test\")");
        sb.AppendLine("_T.__set_locate(__nebra_locate)");
        if (quiet) sb.AppendLine("_T.__set_quiet(true)");
        if (!string.IsNullOrEmpty(filter))
            sb.AppendLine($"_T.__set_filter({EscapeLuaString(filter)})");

        foreach (var (lua, source) in compiledFiles)
        {
            sb.AppendLine($"_T.__begin_file({EscapeLuaString(source)})");
            sb.AppendLine($"dofile({EscapeLuaString(lua)})");
        }

        sb.AppendLine("_T.__summary()");
        sb.AppendLine("if _T.__results().failed > 0 then os.exit(1) end");
        return sb.ToString();
    }

    private static string EscapeLuaString(string s)
    {
        return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";
    }

    #region nebra repl

    private static async Task<int> RunReplAsync(string[] args)
    {
        var configPath = Path.Combine(Environment.CurrentDirectory, "nebra.toml");
        if (!TryLoadProjectConfig(configPath, out var config)) return 1;

        NebraRuntime CreateRuntime()
        {
            var rt = new NebraRuntime();
            var modulesDir = Path.Combine(Environment.CurrentDirectory, "nebra_modules");
            if (Directory.Exists(modulesDir)) rt.AddPackagePath(modulesDir);
            return rt;
        }

        var runtime = CreateRuntime();
        try
        {
            PrintReplHeader(config);

            var buffer = new StringBuilder();
            while (true)
            {
                Console.Write(buffer.Length == 0 ? "[36mnebra>[0m " : "[2m...>[0m ");
                var line = Console.ReadLine();
                if (line == null)
                {
                    Console.WriteLine();
                    break;
                }

                if (buffer.Length == 0 && line.TrimStart().StartsWith(':'))
                {
                    var (action, replacement) = HandleReplCommand(line.Trim(), runtime, config);
                    if (action == ReplCommandResult.Quit) break;
                    if (action == ReplCommandResult.Reset)
                    {
                        runtime.Dispose();
                        runtime = CreateRuntime();
                        Console.WriteLine("REPL state cleared.");
                    }
                    if (replacement != null)
                    {
                        EvaluateRepl(runtime, config, replacement);
                    }
                    continue;
                }

                if (buffer.Length > 0) buffer.Append('\n');
                buffer.Append(line);

                if (IsReplInputIncomplete(buffer.ToString())) continue;

                var input = buffer.ToString();
                buffer.Clear();

                if (string.IsNullOrWhiteSpace(input)) continue;

                EvaluateRepl(runtime, config, input);
            }
        }
        finally
        {
            runtime.Dispose();
        }

        return 0;
    }

    private static void PrintReplHeader(Config config)
    {
        Console.WriteLine($"[1mNebra REPL[0m {GetNebraVersion()} (target {config.Target}). Type [36m:help[0m for commands, [36m:quit[0m to exit.");
        Console.WriteLine("[2mNote: top-level `local` declarations don't persist between inputs — use `name = ...` for globals.[0m");
    }

    private enum ReplCommandResult { Continue, Quit, Reset }

    private static (ReplCommandResult Action, string? Replacement) HandleReplCommand(
        string cmd, NebraRuntime runtime, Config config)
    {
        var parts = cmd.Split(' ', 2);
        switch (parts[0])
        {
            case ":quit":
            case ":exit":
            case ":q":
                return (ReplCommandResult.Quit, null);
            case ":help":
            case ":h":
            case ":?":
                PrintReplHelp();
                return (ReplCommandResult.Continue, null);
            case ":clear":
                Console.Clear();
                return (ReplCommandResult.Continue, null);
            case ":reset":
                return (ReplCommandResult.Reset, null);
            case ":load":
            case ":l":
                if (parts.Length < 2)
                {
                    Console.Error.WriteLine("Usage: :load <path-to-.neb-file>");
                    return (ReplCommandResult.Continue, null);
                }
                var path = parts[1].Trim().Trim('"');
                if (!File.Exists(path))
                {
                    Console.Error.WriteLine($":load: file not found: {path}");
                    return (ReplCommandResult.Continue, null);
                }
                try
                {
                    return (ReplCommandResult.Continue, File.ReadAllText(path));
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($":load: {ex.Message}");
                    return (ReplCommandResult.Continue, null);
                }
            default:
                Console.Error.WriteLine($"Unknown REPL command: {parts[0]}. Type :help for available commands.");
                return (ReplCommandResult.Continue, null);
        }
    }

    private static void PrintReplHelp()
    {
        Console.WriteLine("REPL commands:");
        Console.WriteLine("  :help, :h        Show this help");
        Console.WriteLine("  :quit, :q        Exit the REPL");
        Console.WriteLine("  :clear           Clear the screen");
        Console.WriteLine("  :reset           Drop all defined globals (fresh runtime)");
        Console.WriteLine("  :load <path>     Read and evaluate a .neb file in this session");
        Console.WriteLine();
        Console.WriteLine("Tips:");
        Console.WriteLine("  • A bare expression like `2 + 2` prints its value automatically.");
        Console.WriteLine("  • Use `name = ...` (no `local`) to define a global that survives.");
        Console.WriteLine("  • Multi-line input continues until brackets/blocks balance.");
    }

    private static void EvaluateRepl(NebraRuntime runtime, Config config, string input)
    {
        config.ReplMode = true;
        if (TryCompileNebraToLua("return " + input, config, out var luaExpr, out _))
        {
            var wrapped = "do local __r = (function() " + luaExpr + " end)(); if __r ~= nil then print(__r) end end";
            runtime.RunChunk(wrapped, "<repl>");
            return;
        }

        if (TryCompileNebraToLua(input, config, out var luaStmt, out var stmtErrors))
        {
            runtime.RunChunk(luaStmt, "<repl>");
            return;
        }

        foreach (var err in stmtErrors)
            Console.Error.WriteLine(err);
    }

    private static bool TryCompileNebraToLua(string source, Config config,
        out string luaSource, out List<string> errors)
    {
        luaSource = "";
        errors = [];
        var compiler = new NebraCompiler { Config = config };
        compiler.AddRawSource(source);
        if (!compiler.Compile())
        {
            errors = compiler.Diagnostics.Diagnostics.Select(d => d.ToString()).ToList();
            return false;
        }

        foreach (var pkg in compiler.Packages.Values)
        {
            foreach (var file in pkg.Files)
            {
                if (!string.IsNullOrEmpty(file.GeneratedLua))
                {
                    luaSource = file.GeneratedLua;
                    return true;
                }
            }
        }

        errors = ["compiler produced no Lua output"];
        return false;
    }

    /// <summary>
    /// Cheap heuristic that decides whether a REPL input chunk is still open
    /// (more lines need to come) by walking the lex tokens and counting how many
    /// block-openers are unmatched. Counts <c>function/do/if/for/while/match/class/
    /// interface/enum/module/repeat</c> against <c>end/until</c>, plus
    /// <c>(</c>/<c>)</c>, <c>[</c>/<c>]</c>, <c>{</c>/<c>}</c>.
    /// </summary>
    private static bool IsReplInputIncomplete(string source)
    {
        try
        {
            var input = new Antlr4.Runtime.AntlrInputStream(source);
            var lexer = new NebraLexer(input);
            lexer.RemoveErrorListeners();
            var stream = new Antlr4.Runtime.CommonTokenStream(lexer);
            stream.Fill();

            var blockDepth = 0;
            var parens = 0;
            var brackets = 0;
            var braces = 0;
            foreach (var tok in stream.GetTokens())
            {
                switch (tok.Type)
                {
                    case NebraLexer.FUNCTION:
                    case NebraLexer.DO:
                    case NebraLexer.IF:
                    case NebraLexer.FOR:
                    case NebraLexer.WHILE:
                    case NebraLexer.MATCH:
                    case NebraLexer.CLASS:
                    case NebraLexer.INTERFACE:
                    case NebraLexer.ENUM:
                    case NebraLexer.MODULE:
                    case NebraLexer.REPEAT:
                        blockDepth++; break;
                    case NebraLexer.END:
                    case NebraLexer.UNTIL:
                        blockDepth--; break;
                    case NebraLexer.LPAREN: parens++; break;
                    case NebraLexer.RPAREN: parens--; break;
                    case NebraLexer.LBRACK: brackets++; break;
                    case NebraLexer.RBRACK: brackets--; break;
                    case NebraLexer.LBRACE: braces++; break;
                    case NebraLexer.RBRACE: braces--; break;
                }
            }
            return blockDepth > 0 || parens > 0 || brackets > 0 || braces > 0;
        }
        catch
        {
            return false;
        }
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

        Console.WriteLine($"[1/5] Compiling {sourceFiles.Length} Nebra file(s)…");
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

        var entryModule = ResolveEntryModule(config, srcDir);
        if (entryModule == null)
        {
            await Console.Error.WriteLineAsync(
                "error: cannot determine entry. Set [entry] in nebra.toml or add src/main.neb or src/index.neb.");
            return 1;
        }

        appName ??= !string.IsNullOrEmpty(config.Name) ? config.Name : Path.GetFileNameWithoutExtension(entryModule);
        appName = SanitizeAppName(appName);
        targetRid ??= RuntimeInformation.RuntimeIdentifier;

        if (targetRid != RuntimeInformation.RuntimeIdentifier)
        {
            await Console.Error.WriteLineAsync(
                $"warning: --target {targetRid} is requested but cross-compile from " +
                $"{RuntimeInformation.RuntimeIdentifier} may need additional .NET workloads.");
        }

        var outExt = targetRid.StartsWith("win", StringComparison.OrdinalIgnoreCase) ? ".exe" : "";
        outPath ??= Path.Combine(Environment.CurrentDirectory, appName + outExt);
        outPath = Path.GetFullPath(outPath);

        Console.WriteLine($"[2/5] Bundle target: {appName}{outExt} for {targetRid}{(aot ? " (AOT — experimental)" : "")}");

        var modules = CollectBundleModules(compiler, srcDir);
        if (modules.Count == 0)
        {
            await Console.Error.WriteLineAsync("error: compilation produced no bundle-able modules.");
            return 1;
        }
        if (!modules.Any(m => m.ModuleName == entryModule))
        {
            await Console.Error.WriteLineAsync(
                $"error: entry module '{entryModule}' was not produced by the compiler. " +
                "Bundle aborted.");
            return 1;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "nebra-compile-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(tempDir, "resources"));

        foreach (var m in modules)
        {
            var path = Path.Combine(tempDir, m.PhysicalName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, m.LuaSource);
        }

        var nebraRuntimePath = ResolveNebraRuntimePath();
        if (nebraRuntimePath == null)
        {
            await Console.Error.WriteLineAsync(
                "error: cannot locate Nebra.Runtime.dll next to the running nebra binary. " +
                "If running from source, build the solution first ('dotnet build Nebra.sln'). " +
                "If running a published binary, make sure the archive was fully extracted.");
            try { Directory.Delete(tempDir, true); } catch { }
            return 1;
        }

        WriteLauncherCsproj(tempDir, appName, targetRid, aot, nebraRuntimePath, modules);
        WriteLauncherProgram(tempDir, modules, entryModule);

        Console.WriteLine($"[3/5] Bundling {modules.Count} module(s) and publishing (this may take a while)…");
        var publishOk = await RunDotnetPublishAsync(tempDir, targetRid);
        if (!publishOk)
        {
            await Console.Error.WriteLineAsync("error: dotnet publish failed.");
            if (keepBuild) await Console.Error.WriteLineAsync($"keep-build: temp dir at {tempDir}");
            else try { Directory.Delete(tempDir, true); } catch { }
            return 1;
        }

        Console.WriteLine("[4/5] Copying binary to output path…");
        var publishedFile = Path.Combine(tempDir, "bin", "Release", "net10.0", targetRid, "publish", appName + outExt);
        if (!File.Exists(publishedFile))
        {
            await Console.Error.WriteLineAsync($"error: published file not found at {publishedFile}");
            if (keepBuild) await Console.Error.WriteLineAsync($"keep-build: temp dir at {tempDir}");
            else try { Directory.Delete(tempDir, true); } catch { }
            return 1;
        }
        File.Copy(publishedFile, outPath, overwrite: true);
        if (!targetRid.StartsWith("win", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                File.SetUnixFileMode(outPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            catch { /* best-effort */ }
        }

        if (!keepBuild)
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
        else
        {
            Console.WriteLine($"keep-build: temp dir retained at {tempDir}");
        }

        var size = new FileInfo(outPath).Length / 1024.0 / 1024.0;
        Console.WriteLine($"[5/5] Done — {appName}{outExt} ({size:0.0} MB) → {outPath}");
        return 0;
    }

    private readonly record struct BundleModule(string ModuleName, string LogicalName, string PhysicalName, string LuaSource);

    /// <summary>
    /// Locates the Nebra.Runtime.dll that ships alongside the running <c>nebra</c>
    /// binary. <see cref="System.Reflection.Assembly.Location"/> returns an empty
    /// string when the assembly is embedded in a SingleFile bundle (warning
    /// IL3000), so we fall back to <see cref="AppContext.BaseDirectory"/> — which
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

    private static List<BundleModule> CollectBundleModules(NebraCompiler compiler, string srcDir)
    {
        var result = new List<BundleModule>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var modulesDir = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "nebra_modules"));
        var normalizedSrc = Path.GetFullPath(srcDir);

        foreach (var pkg in compiler.Packages.Values)
        {
            foreach (var file in pkg.Files)
            {
                if (string.IsNullOrEmpty(file.GeneratedLua)) continue;
                if (file.Filename == null) continue;
                if (!file.Filename.EndsWith(".neb", StringComparison.OrdinalIgnoreCase)) continue;
                if (file.Filename.EndsWith(".d.neb", StringComparison.OrdinalIgnoreCase)) continue;
                if (!IsUnderDirectory(file.Filename, normalizedSrc)) continue;

                var moduleName = ModuleNameFor(file.Filename, normalizedSrc, modulesDir);
                if (moduleName == null) continue;
                if (!seen.Add(moduleName)) continue;

                var logicalName = moduleName + ".lua";
                var physicalName = "resources/" + moduleName.Replace('/', '_') + ".lua";
                result.Add(new BundleModule(moduleName, logicalName, physicalName, file.GeneratedLua));
            }
        }

        // Pre-built .lua files inside nebra_modules/ (not produced by NebraCompiler).
        // These are how pure-Lua packages or pre-compiled Nebra packages ship. A dependency's
        // sources are compiled into the type universe but never bundled from there: it built its
        // own output under its own configuration, and that is the code its callers expect.
        if (Directory.Exists(modulesDir))
        {
            foreach (var luaPath in Directory.GetDirectories(modulesDir).SelectMany(pkgDir => InstalledPackages.EnumerateFilesSafely(pkgDir, "*.lua")))
            {
                var moduleName = ModuleNameFor(luaPath, normalizedSrc, modulesDir);
                if (moduleName == null) continue;
                if (!seen.Add(moduleName)) continue;

                string luaSource;
                try { luaSource = File.ReadAllText(luaPath); }
                catch { continue; }

                var logicalName = moduleName + ".lua";
                var physicalName = "resources/" + moduleName.Replace('/', '_') + ".lua";
                result.Add(new BundleModule(moduleName, logicalName, physicalName, luaSource));
            }
        }

        return result;
    }

    /// <summary>
    /// Maps a source file path to the Lua module name that <c>require(...)</c> would use.
    /// Files under <paramref name="srcDir"/> use their relative path; files inside
    /// <c>nebra_modules/&lt;pkg&gt;/</c> become <c>&lt;pkg&gt;</c> (for init.lua / init.neb) or
    /// <c>&lt;pkg&gt;/&lt;rel&gt;</c>. Returns null for files outside both roots.
    /// </summary>
    private static string? ModuleNameFor(string filePath, string srcDir, string modulesDir)
    {
        var full = Path.GetFullPath(filePath);
        if (full.StartsWith(srcDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || full.Equals(srcDir, StringComparison.OrdinalIgnoreCase))
        {
            var rel = Path.GetRelativePath(srcDir, full).Replace('\\', '/');
            return StripNebraOrLuaExt(rel);
        }

        if (full.StartsWith(modulesDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            var rel = Path.GetRelativePath(modulesDir, full).Replace('\\', '/');
            // rel = "<pkg>/<sub-path>.lua" → split off pkg, then strip init.
            var slash = rel.IndexOf('/');
            if (slash < 0) return null;
            var pkg = rel[..slash];
            var inner = StripNebraOrLuaExt(rel[(slash + 1)..]);
            if (inner == "init" || string.IsNullOrEmpty(inner)) return pkg;
            return pkg + "/" + inner;
        }

        return null;
    }

    private static string StripNebraOrLuaExt(string rel)
    {
        if (rel.EndsWith(".neb", StringComparison.OrdinalIgnoreCase)) return rel[..^4];
        if (rel.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)) return rel[..^4];
        return rel;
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

    private static string? ResolveEntryModule(Config config, string srcDir)
    {
        string? entryFile = null;
        if (!string.IsNullOrEmpty(config.Entry))
        {
            var candidate = Path.Combine(srcDir, config.Entry);
            if (!Path.HasExtension(candidate)) candidate += ".neb";
            if (File.Exists(candidate)) entryFile = candidate;
        }
        else
        {
            foreach (var c in new[] { "main.neb", "index.neb" })
            {
                var p = Path.Combine(srcDir, c);
                if (File.Exists(p)) { entryFile = p; break; }
            }
        }
        if (entryFile == null) return null;
        var rel = Path.GetRelativePath(srcDir, entryFile).Replace('\\', '/');
        return rel.EndsWith(".neb", StringComparison.OrdinalIgnoreCase) ? rel[..^4] : rel;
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

    private static void WriteLauncherCsproj(
        string tempDir, string appName, string rid, bool aot,
        string nebraRuntimeDll, List<BundleModule> modules)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<Project Sdk=\"Microsoft.NET.Sdk\">");
        sb.AppendLine("  <PropertyGroup>");
        sb.AppendLine("    <OutputType>Exe</OutputType>");
        sb.AppendLine("    <TargetFramework>net10.0</TargetFramework>");
        sb.AppendLine("    <Nullable>enable</Nullable>");
        sb.AppendLine("    <ImplicitUsings>enable</ImplicitUsings>");
        sb.AppendLine($"    <AssemblyName>{appName}</AssemblyName>");
        sb.AppendLine($"    <RuntimeIdentifier>{rid}</RuntimeIdentifier>");
        sb.AppendLine("    <SelfContained>true</SelfContained>");
        if (aot)
        {
            sb.AppendLine("    <PublishAot>true</PublishAot>");
        }
        else
        {
            sb.AppendLine("    <PublishSingleFile>true</PublishSingleFile>");
            sb.AppendLine("    <IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>");
            sb.AppendLine("    <InvariantGlobalization>true</InvariantGlobalization>");
        }
        sb.AppendLine("  </PropertyGroup>");
        sb.AppendLine("  <ItemGroup>");
        sb.AppendLine($"    <Reference Include=\"Nebra.Runtime\"><HintPath>{nebraRuntimeDll}</HintPath></Reference>");
        sb.AppendLine("    <PackageReference Include=\"KeraLua\" Version=\"1.4.9\" />");
        sb.AppendLine("  </ItemGroup>");
        sb.AppendLine("  <ItemGroup>");
        foreach (var m in modules)
        {
            sb.AppendLine($"    <EmbeddedResource Include=\"{m.PhysicalName}\" LogicalName=\"{m.LogicalName}\" />");
        }
        sb.AppendLine("  </ItemGroup>");
        sb.AppendLine("</Project>");
        File.WriteAllText(Path.Combine(tempDir, "Launcher.csproj"), sb.ToString());
    }

    private static void WriteLauncherProgram(string tempDir, List<BundleModule> modules, string entryModule)
    {
        var sb = new StringBuilder();
        sb.AppendLine("using Nebra.Runtime;");
        sb.AppendLine();
        sb.AppendLine("internal static class Program");
        sb.AppendLine("{");
        sb.AppendLine("    private static readonly (string Module, string Resource)[] _modules = new[]");
        sb.AppendLine("    {");
        foreach (var m in modules)
        {
            sb.AppendLine($"        (\"{EscapeCSharp(m.ModuleName)}\", \"{EscapeCSharp(m.LogicalName)}\"),");
        }
        sb.AppendLine("    };");
        sb.AppendLine();
        sb.AppendLine($"    private const string EntryModule = \"{EscapeCSharp(entryModule)}\";");
        sb.AppendLine();
        sb.AppendLine("    public static int Main(string[] args)");
        sb.AppendLine("    {");
        sb.AppendLine("        using var rt = new NebraRuntime();");
        sb.AppendLine("        var asm = typeof(Program).Assembly;");
        sb.AppendLine("        foreach (var (mod, res) in _modules)");
        sb.AppendLine("        {");
        sb.AppendLine("            if (!rt.RegisterEmbeddedModule(mod, asm, res))");
        sb.AppendLine("            {");
        sb.AppendLine("                Console.Error.WriteLine($\"failed to register module {mod}\");");
        sb.AppendLine("                return 1;");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        if (args.Length > 0)");
        sb.AppendLine("        {");
        sb.AppendLine("            var quoted = string.Join(\", \", args.Select(a => \"\\\"\" + a.Replace(\"\\\\\", \"\\\\\\\\\").Replace(\"\\\"\", \"\\\\\\\"\") + \"\\\"\"));");
        sb.AppendLine("            rt.RunChunk(\"arg = { \" + quoted + \" }\", \"<args>\");");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        return rt.RequireAndRun(EntryModule) ? 0 : 1;");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        File.WriteAllText(Path.Combine(tempDir, "Program.cs"), sb.ToString());
    }

    private static string EscapeCSharp(string s)
        => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static async Task<bool> RunDotnetPublishAsync(string projDir, string rid)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"publish Launcher.csproj -c Release -r {rid} --nologo -v quiet",
            WorkingDirectory = projDir,
            UseShellExecute = false,
        };
        using var p = Process.Start(psi);
        if (p == null) return false;
        await p.WaitForExitAsync();
        return p.ExitCode == 0;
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
