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
            return Apply(graph, config, projectDir, opts, () => SaveLockfile(graph, projectDir, opts));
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

            foreach (var other in GroupsReplacedBy(group)) DependenciesOf(config, other).Remove(name);
            DependenciesOf(config, group)[name] = specString;

            var updating = new InstallOptions
            {
                NoRegistryCache = opts.NoRegistryCache,
                AllowAllScripts = opts.AllowAllScripts,
                AllowedScriptPackages = opts.AllowedScriptPackages,
                UpdatedPackages = [name],
            };
            var graph = await new DependencyResolver(projectDir, lockfile, updating).ResolveAsync(config);
            return Apply(graph, config, projectDir, updating, () =>
            {
                ChangeManifest(graph, projectDir, updating, manifest => Added(manifest, name, specString, group));
                Console.WriteLine($"Added {name} -> {specString}");
            });
        });
    }

    /// <summary>
    /// Removes a dependency from the <c>nebra.toml</c> of the project and from <c>nebra_modules/</c>.
    /// Nothing is changed when that fails.
    /// </summary>
    public Task<int> RemoveAsync(string name, Config config, string projectDir, InstallOptions opts)
    {
        return ReportErrorsAsync(async () =>
        {
            var key = DependencyNamed(config, name)
                      ?? throw new PackageManagerException($"'{name}' is not a declared dependency.");
            Removed(await File.ReadAllTextAsync(ManifestPath(projectDir)), key);
            foreach (var dependencies in new[] { config.Dependencies, config.DevDependencies, config.PeerDependencies }) dependencies.Remove(key);

            var lockfile = Lockfile.Load(LockfilePath(projectDir));
            var graph = await new DependencyResolver(projectDir, lockfile, opts).ResolveAsync(config);
            return Apply(graph, config, projectDir, opts, () =>
            {
                ChangeManifest(graph, projectDir, opts, manifest => Removed(manifest, key));
                Console.WriteLine(key == name ? $"Removed {name}" : $"Removed {key} (added as '{name}')");
            });
        });
    }

    private static string Added(string manifest, string name, string specifier, DependencyGroup group)
    {
        foreach (var other in GroupsReplacedBy(group)) manifest = ManifestEditor.Remove(manifest, name, other) ?? manifest;
        return ManifestEditor.AddOrUpdate(manifest, group, name, specifier);
    }

    private static string Removed(string manifest, string name)
    {
        return ManifestEditor.Remove(manifest, name, DependencyGroup.Runtime, DependencyGroup.Dev, DependencyGroup.Peer)
               ?? throw new PackageManagerException($"'{name}' is declared in a file nebra.toml extends; remove it there.");
    }

    /// <summary>
    /// Writes <c>nebra.toml</c>, as it is now with <paramref name="change"/>, and the lockfile that
    /// belongs to it: both of them, or none when one cannot be written.
    /// </summary>
    private static void ChangeManifest(DependencyGraph graph, string projectDirectory, InstallOptions options, Func<string, string> change)
    {
        var path = ManifestPath(projectDirectory);
        var before = File.ReadAllText(path);
        File.WriteAllText(path, change(before));
        try
        {
            SaveLockfile(graph, projectDirectory, options);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            File.WriteAllText(path, before);
            throw;
        }
    }

    private static void SaveLockfile(DependencyGraph graph, string projectDirectory, InstallOptions options)
    {
        if (!options.Frozen) graph.Lockfile.Save(LockfilePath(projectDirectory));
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

    private static string ManifestPath(string projectDirectory) => Path.Combine(projectDirectory, PackageManifest.FileName);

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

    /// <summary>
    /// Makes <c>nebra_modules/</c> hold the packages of <paramref name="graph"/> and no others, and
    /// lets <paramref name="save"/> write what the project declares. When a package cannot be linked
    /// or one of its scripts fails, nothing is written and <c>nebra_modules/</c> is as it was.
    /// </summary>
    private static int Apply(DependencyGraph graph, Config config, string projectDirectory, InstallOptions options, Action save)
    {
        var skippedScripts = new List<string>();
        using (var modules = new ModulesDirectory(projectDirectory))
        {
            modules.Prepare();
            modules.Prune(graph.Packages.Select(package => package.Name));
            foreach (var package in graph.Packages)
            {
                if (Link(package, modules, config.Install.Linker, options, skippedScripts)) continue;

                Console.Error.WriteLine($"error: '{package.Name}' could not be installed, because one of its scripts failed. Nothing was changed.");
                return 1;
            }

            modules.Finish(save);
        }

        if (graph.Packages.Count > 0) GitIgnore.Add(projectDirectory, InstalledPackages.ModulesDirName);
        ReportSkippedScripts(skippedScripts, options);
        foreach (var warning in PeerRequirements.Unfulfilled(config, graph.Packages).Concat(DeclaredModules.UnderOtherNames(config, graph.Packages))) Console.Error.WriteLine($"warning: {warning}");
        Console.WriteLine(graph.Packages.Count > 0 ? $"Installed {graph.Packages.Count} package(s) into nebra_modules/." : "No dependencies.");
        return 0;
    }

    /// <summary>
    /// Links one package, with its install scripts before and after when those are allowed. For a
    /// package from git they run in a copy instead of the store, which other projects use as well.
    /// The copy stays in later installations that do not allow the scripts. A local directory is
    /// used as it is, so its scripts run there.
    /// </summary>
    private static bool Link(ResolvedPackage package, ModulesDirectory modules, LinkerKind linker, InstallOptions options, List<string> skippedScripts)
    {
        var before = package.Manifest?.Scripts.PreInstall ?? [];
        var after = package.Manifest?.Scripts.PostInstall ?? [];
        var hasScripts = before.Count + after.Count > 0;
        var isAllowed = options.IsScriptAllowed(package.Name);
        if (hasScripts && !package.Entry.IsLocal)
        {
            if (isAllowed) return RunScriptsInCopy(package, modules, before, after);
            if (modules.KeepScripted(package.Name, package.Entry.Integrity)) return true;
        }

        if (!isAllowed && before.Count > 0) skippedScripts.Add($"  {package.Name}: pre_install ({before.Count} cmd)");
        if (!isAllowed && after.Count > 0) skippedScripts.Add($"  {package.Name}: post_install ({after.Count} cmd)");

        if (isAllowed && !ShellScript.RunAll(before, $"{package.Name}:pre_install", package.Directory)) return false;

        var target = Put(package, modules, "Linking", path => Linker.Link(package.Directory, path, linker));
        return !isAllowed || ShellScript.RunAll(after, $"{package.Name}:post_install", target);
    }

    private static bool RunScriptsInCopy(ResolvedPackage package, ModulesDirectory modules, List<string> before, List<string> after)
    {
        var target = Put(package, modules, "Copying", path => Linker.Copy(package.Directory, path));
        if (!ShellScript.RunAll(before, $"{package.Name}:pre_install", target) || !ShellScript.RunAll(after, $"{package.Name}:post_install", target)) return false;

        modules.Scripted.Add(package.Name, package.Entry.Integrity, target);
        return true;
    }

    private static string Put(ResolvedPackage package, ModulesDirectory modules, string activity, Action<string> link)
    {
        using var spinner = new Spinner($"{activity} {package.Name}...");
        return modules.Put(package.Name, link);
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
