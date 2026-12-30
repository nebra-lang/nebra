using Nebra.Configuration;

namespace Nebra.PackageManager;

public sealed class InstallOptions
{
    public bool IncludeDev { get; init; } = true;

    /// <summary>Installs exactly what the lockfile pins, and fails when it does not match <c>nebra.toml</c>.</summary>
    public bool Frozen { get; init; } = false;

    /// <summary>Installs from the store and the cached clones and index alone.</summary>
    public bool Offline { get; init; } = false;

    /// <summary>Bypass the cached registry index and force a refresh from the network.</summary>
    public bool NoRegistryCache { get; init; } = false;

    /// <summary>
    /// When true, lifecycle scripts (<c>pre_install</c>/<c>post_install</c>) of every fetched
    /// dependency are executed. Mutually exclusive with <see cref="AllowedScriptPackages"/>;
    /// if both are set, the latter wins.
    /// </summary>
    public bool AllowAllScripts { get; init; } = false;

    /// <summary>
    /// Allow-list of package names whose lifecycle scripts may run. Empty means none.
    /// Ignored when <see cref="AllowAllScripts"/> is true and this set is empty.
    /// </summary>
    public HashSet<string> AllowedScriptPackages { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The packages whose locked commit is given up for the newest one their specifier allows,
    /// all of them when <c>null</c>.
    /// </summary>
    public IReadOnlyCollection<string>? UpdatedPackages { get; init; } = [];

    internal bool IsScriptAllowed(string pkgName)
    {
        if (AllowedScriptPackages.Count > 0)
            return AllowedScriptPackages.Contains(pkgName);
        return AllowAllScripts;
    }

    internal bool IsUpdated(string name) => UpdatedPackages == null || UpdatedPackages.Contains(name);
}

/// <summary>
/// Top-level orchestrator for <c>nebra install</c>. Resolves the dependency graph starting
/// from the project manifest, fetches each package into the global store, writes the
/// lockfile and links everything into <c>nebra_modules/</c>.
/// </summary>
public sealed class Installer
{
    /// <summary>Installs what <paramref name="config"/> depends on. Returns the exit code of the command.</summary>
    public Task<int> InstallAsync(Config config, string projectDir, InstallOptions opts)
    {
        return ReportErrorsAsync(async () =>
        {
            var lockfile = opts.UpdatedPackages == null ? null : Lockfile.Load(LockfilePath(projectDir));
            RequireKnown(opts.UpdatedPackages ?? [], config, lockfile);
            var graph = await new DependencyResolver(projectDir, lockfile, opts).ResolveAsync(config);
            return Apply(graph, config, projectDir, opts);
        });
    }

    /// <summary>
    /// Adds the package behind <paramref name="specString"/> to the <c>nebra.toml</c> of the
    /// project and installs it. Nothing is changed when that fails.
    /// </summary>
    public Task<int> AddAsync(string specString, Config config, string projectDir, DependencyGroup group, InstallOptions opts)
    {
        return ReportErrorsAsync(async () =>
        {
            var spec = PackageSpec.Parse(specString);
            var lockfile = Lockfile.Load(LockfilePath(projectDir));
            var name = await new DependencyResolver(projectDir, lockfile, opts).NameOfAsync(spec);
            if (!PackageName.IsValid(name))
                throw new PackageManagerException($"'{specString}' names itself '{name}', which is not a valid package name");

            var manifestPath = Path.Combine(projectDir, PackageManifest.FileName);
            var manifest = await File.ReadAllTextAsync(manifestPath);
            foreach (var other in GroupsReplacedBy(group))
            {
                DependenciesOf(config, other).Remove(name);
                manifest = ManifestEditor.Remove(manifest, name, other) ?? manifest;
            }

            DependenciesOf(config, group)[name] = specString;
            manifest = ManifestEditor.AddOrUpdate(manifest, group, name, specString);

            var updating = new InstallOptions
            {
                NoRegistryCache = opts.NoRegistryCache,
                AllowAllScripts = opts.AllowAllScripts,
                AllowedScriptPackages = opts.AllowedScriptPackages,
                UpdatedPackages = [name],
            };
            var graph = await new DependencyResolver(projectDir, lockfile, updating).ResolveAsync(config);

            await File.WriteAllTextAsync(manifestPath, manifest);
            Console.WriteLine($"Added {name} -> {specString}");
            return Apply(graph, config, projectDir, updating);
        });
    }

    /// <summary>Removes a dependency from the <c>nebra.toml</c> of the project and from <c>nebra_modules/</c>.</summary>
    public async Task<int> RemoveAsync(string name, Config config, string projectDir, InstallOptions opts)
    {
        var exitCode = await ReportErrorsAsync(async () =>
        {
            var key = DependencyNamed(config, name)
                      ?? throw new PackageManagerException($"'{name}' is not a declared dependency.");

            var manifestPath = Path.Combine(projectDir, PackageManifest.FileName);
            var manifest = ManifestEditor.Remove(await File.ReadAllTextAsync(manifestPath), key, DependencyGroup.Runtime, DependencyGroup.Dev, DependencyGroup.Peer)
                           ?? throw new PackageManagerException($"'{key}' is declared in a file nebra.toml extends; remove it there.");

            await File.WriteAllTextAsync(manifestPath, manifest);
            foreach (var dependencies in new[] { config.Dependencies, config.DevDependencies, config.PeerDependencies }) dependencies.Remove(key);
            Console.WriteLine(key == name ? $"Removed {name}" : $"Removed {key} (added as '{name}')");
            return 0;
        });
        return exitCode == 0 ? await InstallAsync(config, projectDir, opts) : exitCode;
    }

    private static async Task<int> ReportErrorsAsync(Func<Task<int>> command)
    {
        try
        {
            return await command();
        }
        catch (Exception exception) when (exception is PackageManagerException or IOException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync($"error: {exception.Message}");
            return 1;
        }
    }

    private static string LockfilePath(string projectDirectory) => Path.Combine(projectDirectory, Lockfile.FileName);

    private static void RequireKnown(IEnumerable<string> names, Config config, Lockfile? lockfile)
    {
        foreach (var name in names)
        {
            if (config.Dependencies.ContainsKey(name) || config.DevDependencies.ContainsKey(name) || lockfile?.Find(name) != null) continue;
            throw new PackageManagerException($"'{name}' is not a dependency of this project.");
        }
    }

    private static Dictionary<string, object> DependenciesOf(Config config, DependencyGroup group) => group switch
    {
        DependencyGroup.Dev => config.DevDependencies,
        DependencyGroup.Peer => config.PeerDependencies,
        _ => config.Dependencies,
    };

    /// <summary>A package is installed as a runtime or a development dependency, not as both. A peer may be a development dependency too.</summary>
    private static DependencyGroup[] GroupsReplacedBy(DependencyGroup group) => group switch
    {
        DependencyGroup.Dev => [DependencyGroup.Runtime],
        DependencyGroup.Runtime => [DependencyGroup.Dev],
        _ => [],
    };

    /// <summary>
    /// The dependency <paramref name="written"/> means: the one of that name, or the one declared
    /// with that specifier, whose version may be left out. What was given to <c>nebra add</c>
    /// works for <c>nebra remove</c> that way, also when the package calls itself something else.
    /// </summary>
    private static string? DependencyNamed(Config config, string written)
    {
        var dependencies = config.Dependencies.Concat(config.DevDependencies).Concat(config.PeerDependencies).ToList();
        if (dependencies.Exists(dependency => dependency.Key == written)) return written;

        if (SpecOf(written) is not { } wanted) return null;

        var declared = dependencies
            .Select(dependency => (dependency.Key, Spec: SpecOf(dependency.Value)))
            .Where(dependency => dependency.Spec != null && AreOfSamePackage(dependency.Spec, wanted))
            .Select(dependency => dependency.Key)
            .Distinct()
            .ToList();
        return declared.Count > 1
            ? throw new PackageManagerException($"'{written}' is declared several times, as {string.Join(" and ", declared.Select(name => $"'{name}'"))}; remove one of them by its name.")
            : declared.FirstOrDefault();
    }

    private static bool AreOfSamePackage(PackageSpec declared, PackageSpec wanted)
    {
        var hasOtherRef = (wanted.Ref ?? wanted.AliasRange) is { } reference && reference != (declared.Ref ?? declared.AliasRange);
        return !hasOtherRef && declared.Identity() == wanted.Identity() && NebraHome.NormalizeSubdir(declared.Subdir) == NebraHome.NormalizeSubdir(wanted.Subdir);
    }

    private static PackageSpec? SpecOf(object value)
    {
        try
        {
            return PackageSpec.FromValue(value);
        }
        catch (PackageManagerException)
        {
            return null;
        }
    }

    /// <summary>Writes the lockfile and makes <c>nebra_modules/</c> hold the packages of <paramref name="graph"/> and no others.</summary>
    private static int Apply(DependencyGraph graph, Config config, string projectDirectory, InstallOptions options)
    {
        var modules = new ModulesDirectory(projectDirectory);
        modules.Prepare();
        if (!options.Frozen) graph.Lockfile.Save(LockfilePath(projectDirectory));
        modules.Prune(graph.Packages.Select(package => package.Name));
        if (graph.Packages.Count == 0)
        {
            Console.WriteLine("No dependencies.");
            return 0;
        }

        var skippedScripts = new List<string>();
        foreach (var package in graph.Packages)
        {
            if (!Link(package, modules.PathFor(package.Name), config.Install.Linker, options, skippedScripts)) return 1;
        }

        GitIgnore.Add(projectDirectory, InstalledPackages.ModulesDirName);
        ReportSkippedScripts(skippedScripts, options);
        foreach (var warning in PeerRequirements.Unfulfilled(config, graph.Packages)) Console.Error.WriteLine($"warning: {warning}");
        Console.WriteLine($"Installed {graph.Packages.Count} package(s) into nebra_modules/.");
        return 0;
    }

    /// <summary>Links one package, with its install scripts before and after when those are allowed.</summary>
    private static bool Link(ResolvedPackage package, string target, LinkerKind linker, InstallOptions options, List<string> skippedScripts)
    {
        var before = package.Manifest?.Scripts.PreInstall ?? [];
        var after = package.Manifest?.Scripts.PostInstall ?? [];
        var isAllowed = options.IsScriptAllowed(package.Name);
        if (!isAllowed && before.Count > 0) skippedScripts.Add($"  {package.Name}: pre_install ({before.Count} cmd)");
        if (!isAllowed && after.Count > 0) skippedScripts.Add($"  {package.Name}: post_install ({after.Count} cmd)");

        if (isAllowed && !ShellScript.RunAll(before, $"{package.Name}:pre_install", package.Directory)) return false;

        using (new Spinner($"Linking {package.Name}..."))
        {
            Linker.Link(package.Directory, target, linker);
        }

        return !isAllowed || ShellScript.RunAll(after, $"{package.Name}:post_install", target);
    }

    private static void ReportSkippedScripts(List<string> skipped, InstallOptions options)
    {
        if (skipped.Count == 0) return;

        Console.WriteLine();
        Console.WriteLine(options.AllowedScriptPackages.Count > 0
            ? "warning: lifecycle scripts skipped for packages not in --allow-scripts list:"
            : "warning: the following packages declared lifecycle scripts that were skipped");
        foreach (var line in skipped) Console.WriteLine(line);
        if (options.AllowedScriptPackages.Count == 0) Console.WriteLine("Run with `--allow-scripts` (or `--allow-scripts=pkg1,pkg2`) to enable.");
    }
}

public enum DependencyGroup
{
    Runtime,
    Dev,
    Peer,
}
