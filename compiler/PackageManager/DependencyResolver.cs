using Nebra.Compiler;
using Nebra.Configuration;

namespace Nebra.PackageManager;

/// <summary>
/// Where a dependency is declared, which its relative paths start from: the directory of the
/// project or package, and for a package from git its repository and commit.
/// </summary>
internal sealed record DependencyOrigin(string Directory, PackageSpec? Repository = null, string? Commit = null);

/// <summary>A dependency as a manifest declares it.</summary>
internal sealed record DependencyRequest(string Name, PackageSpec Spec, string RequiredBy, DependencyOrigin Origin);

/// <summary>A package that is on disk, with its entry for the lockfile.</summary>
internal sealed record ResolvedPackage(LockedPackage Entry, PackageSpec Spec, DependencyOrigin Origin, Config? Manifest)
{
    public string Name => Entry.Name;

    public string Directory => Origin.Directory;
}

/// <summary>The packages to install, in the order they were found, and the lockfile that pins them.</summary>
internal sealed record DependencyGraph(List<ResolvedPackage> Packages, Lockfile Lockfile);

/// <summary>
/// Turns the dependencies of a project into packages in the store. What <paramref name="lockfile"/>
/// pins stays at its commit and needs no network once it is in the store; everything else is
/// looked up in its repository.
/// </summary>
internal sealed class DependencyResolver(string projectDirectory, Lockfile? lockfile, InstallOptions options)
{
    private readonly GitFetcher _fetcher = new();

    /// <summary>
    /// Resolves the dependencies declared in <paramref name="config"/> and theirs. The project
    /// has the last word: a package it declares itself is used however others ask for it.
    /// </summary>
    public async Task<DependencyGraph> ResolveAsync(Config config)
    {
        var origin = new DependencyOrigin(projectDirectory);
        var roots = Requests(config.Dependencies, "nebra.toml", origin);
        var developmentRoots = Requests(config.DevDependencies, "nebra.toml", origin)
            .Where(request => !config.Dependencies.ContainsKey(request.Name))
            .ToList();

        var included = options.IncludeDev ? [.. roots, .. developmentRoots] : roots;
        var excluded = options.IncludeDev ? [] : developmentRoots;
        if (options.Frozen && lockfile == null && roots.Count + developmentRoots.Count > 0)
        {
            throw new PackageManagerException(
                $"there is no {Lockfile.FileName} for --frozen to install from. Run `nebra install` without it and commit the lockfile.");
        }

        var packages = await ResolveAllAsync(included, excluded.ToDictionary(request => request.Name, StringComparer.Ordinal));
        return new DependencyGraph(packages, LockfileOf(packages, excluded));
    }

    /// <summary>
    /// The name the package behind <paramref name="spec"/> is installed under when it is added:
    /// the one it gives itself, else the one it was asked for by.
    /// </summary>
    public async Task<string> NameOfAsync(PackageSpec spec)
    {
        var origin = new DependencyOrigin(projectDirectory);
        if (spec.Kind == SpecKind.File)
        {
            var directory = DirectoryOf(spec, origin);
            return NameIn(PackageManifest.Load(directory)) ?? new DirectoryInfo(directory).Name;
        }

        var repository = spec.Kind == SpecKind.Alias ? await Registry.FindAsync(spec, options.NoRegistryCache, options.Offline) : spec;
        var (commit, _) = await _fetcher.FindCommitAsync(repository, options.Offline);
        var package = await _fetcher.EnsurePackageAsync(repository, commit, options.Offline);
        return NameIn(PackageManifest.Load(package)) ?? spec.AliasName ?? NebraHome.NormalizeSubdir(repository.Subdir)?.Split('/')[^1] ?? repository.Repo!;
    }

    private static string? NameIn(Config? manifest)
    {
        return string.IsNullOrWhiteSpace(manifest?.Name) ? null : manifest.Name;
    }

    private static List<DependencyRequest> Requests(Dictionary<string, object> dependencies, string requiredBy, DependencyOrigin origin)
    {
        return dependencies.Select(dependency => new DependencyRequest(dependency.Key, SpecOf(dependency, requiredBy), requiredBy, origin)).ToList();
    }

    private static PackageSpec SpecOf(KeyValuePair<string, object> dependency, string requiredBy)
    {
        try
        {
            PackageName.Require(dependency.Key);
            return PackageSpec.FromValue(dependency.Value);
        }
        catch (PackageManagerException exception)
        {
            throw new PackageManagerException($"invalid dependency '{dependency.Key}' in {requiredBy}: {exception.Message}");
        }
    }

    private async Task<List<ResolvedPackage>> ResolveAllAsync(List<DependencyRequest> roots, Dictionary<string, DependencyRequest> excluded)
    {
        var packages = new List<ResolvedPackage>();
        var byName = new Dictionary<string, ResolvedPackage>(StringComparer.Ordinal);
        var declared = roots.Select(root => root.Name).Concat(excluded.Keys).ToHashSet(StringComparer.Ordinal);
        var pending = new Queue<DependencyRequest>(roots);
        while (pending.TryDequeue(out var request))
        {
            if (byName.TryGetValue(request.Name, out var present))
            {
                await WarnAboutConflictAsync(request, present, declared.Contains(request.Name));
                continue;
            }

            var package = await ResolveOneAsync(excluded.GetValueOrDefault(request.Name, request));
            packages.Add(package);
            byName.Add(package.Name, package);
            foreach (var dependency in Requests(package.Manifest?.Dependencies ?? [], $"the nebra.toml of '{package.Name}'", package.Origin))
            {
                package.Entry.Deps.Add(dependency.Name);
                pending.Enqueue(dependency);
            }
        }

        return packages;
    }

    /// <summary>
    /// Says which of two specifiers of a package is used. The one of the project always is, so then
    /// the advice is about the version it asks for.
    /// </summary>
    private async Task WarnAboutConflictAsync(DependencyRequest request, ResolvedPackage present, bool isDeclaredByProject)
    {
        if (request.Spec.Raw == present.Entry.Spec || await IsSatisfiedByAsync(request, present)) return;

        var advice = isDeclaredByProject
            ? $"The one your project declares is used. Change it in your nebra.toml if that does not work."
            : $"Keeping the first. Add '{request.Name}' to the dependencies in nebra.toml to choose one.";
        Console.Error.WriteLine(
            $"warning: '{request.Name}' requested twice with different specs ('{present.Entry.Spec}' vs '{request.Spec.Raw}' in {request.RequiredBy}). {advice}");
    }

    /// <summary>Whether the package that was picked for another request is one <paramref name="request"/> accepts as well.</summary>
    private async Task<bool> IsSatisfiedByAsync(DependencyRequest request, ResolvedPackage present)
    {
        if (request.Spec.Kind == SpecKind.File) return IsSameDirectory(request, present);

        var wanted = request.Spec.Ref ?? request.Spec.AliasRange ?? "";
        var isAccepted = wanted.Length == 0 || wanted == (present.Spec.Ref ?? present.Spec.AliasRange)
                         || SemVerRange.TryParse(wanted, out var range) && SemVer.TryParse(present.Entry.Version ?? "", out var version) && range!.Satisfies(version!);
        return isAccepted && await IsSamePackageAsync(request.Spec, present);
    }

    private static bool IsSameDirectory(DependencyRequest request, ResolvedPackage present)
    {
        if (request.Origin.Repository is { } repository)
            return present.Entry.Commit == request.Origin.Commit && present.Origin.Repository?.IsSamePackageAs(repository with { Subdir = SubdirOf(request.Spec, repository) }) == true;

        return present.Origin.Repository == null && SourcePaths.IsSame(Path.GetFullPath(Path.Combine(request.Origin.Directory, request.Spec.Path!)), present.Directory);
    }

    private async Task<bool> IsSamePackageAsync(PackageSpec wanted, ResolvedPackage present)
    {
        if (present.Origin.Repository is not { } repository) return false;
        if (wanted.IsSamePackageAs(present.Spec)) return true;

        return (wanted.Kind == SpecKind.Alias ? await RegisteredRepositoryAsync(wanted) : wanted)?.IsSamePackageAs(repository) == true;
    }

    /// <summary>
    /// The repository of a name in the registry, or <c>null</c> where that is not known. The cached
    /// index is asked first, however old it is, as a project that is locked needs the network for nothing else.
    /// </summary>
    private async Task<PackageSpec?> RegisteredRepositoryAsync(PackageSpec alias)
    {
        foreach (var isOffline in options.Offline ? new[] { true } : [true, false])
        {
            try
            {
                return await Registry.FindAsync(alias, false, isOffline);
            }
            catch (PackageManagerException)
            {
            }
        }

        return null;
    }

    private async Task<ResolvedPackage> ResolveOneAsync(DependencyRequest request)
    {
        using var spinner = new Spinner($"Resolving {request.Name}...");
        try
        {
            var package = request.Spec.Kind switch
            {
                SpecKind.File when request.Origin.Repository != null => await ResolveInRepositoryAsync(request),
                SpecKind.File => ResolveDirectory(request),
                SpecKind.Alias => await ResolveGitAsync(request, await RepositoryOfAsync(request)),
                _ => await ResolveGitAsync(request, request.Spec),
            };
            spinner.Stop($"  resolved {Describe(package.Entry)}");
            return package;
        }
        catch (PackageManagerException exception)
        {
            spinner.Stop();
            throw new PackageManagerException($"failed to install '{request.Name}' (required by {request.RequiredBy}): {exception.Message}");
        }
    }

    private static string Describe(LockedPackage entry)
    {
        var commit = entry.Commit.Length > 0 ? "@" + entry.Commit[..8] : "";
        var version = entry.Version != null ? $" ({entry.Version})" : "";
        return $"{entry.Name} -> {entry.Resolved}{commit}{version}";
    }

    private ResolvedPackage ResolveDirectory(DependencyRequest request)
    {
        var directory = DirectoryOf(request.Spec, request.Origin);
        var entry = lockfile?.Find(request.Name);
        if (options.Frozen && (entry is not { IsLocal: true } || entry.Spec != request.Spec.Raw || !SourcePaths.IsSame(PathOf(entry.Resolved), directory))) throw Outdated(request);

        var package = new LockedPackage
        {
            Name = request.Name,
            Spec = request.Spec.Raw,
            Resolved = PackageSpec.FilePrefix + Path.GetRelativePath(projectDirectory, directory).Replace('\\', '/'),
        };
        return new ResolvedPackage(package, request.Spec, new DependencyOrigin(directory), PackageManifest.Load(directory));
    }

    private string DirectoryOf(PackageSpec spec, DependencyOrigin origin)
    {
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(origin.Directory, spec.Path!)));
        if (File.Exists(directory))
            throw new PackageManagerException($"'{directory}' of '{spec.Raw}' is a file, but a package is a directory");
        if (!Directory.Exists(directory))
            throw new PackageManagerException($"the directory '{directory}' of '{spec.Raw}' does not exist");
        if (SourcePaths.IsSame(directory, projectDirectory))
            throw new PackageManagerException($"'{spec.Raw}' is the project itself");
        return directory;
    }

    private string PathOf(string resolved)
    {
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(projectDirectory, resolved[PackageSpec.FilePrefix.Length..])));
    }

    /// <summary>
    /// Resolves the <c>file:</c> dependency of a package that came from git: another directory of
    /// the same repository at the same commit.
    /// </summary>
    private Task<ResolvedPackage> ResolveInRepositoryAsync(DependencyRequest request)
    {
        var repository = request.Origin.Repository!;
        var located = repository with { Raw = request.Spec.Raw, Ref = null, Subdir = SubdirOf(request.Spec, repository) };
        return ResolveGitAsync(request, located, request.Origin.Commit);
    }

    private static string? SubdirOf(PackageSpec spec, PackageSpec repository)
    {
        var path = spec.Path!.Replace('\\', '/');
        var segments = new List<string>(NebraHome.NormalizeSubdir(repository.Subdir)?.Split('/') ?? []);
        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".") continue;

            if (segment != "..") segments.Add(segment);
            else if (segments.Count > 0) segments.RemoveAt(segments.Count - 1);
            else throw OutsideOfRepository(spec);
        }

        return Path.IsPathRooted(path) ? throw OutsideOfRepository(spec) : NebraHome.NormalizeSubdir(string.Join('/', segments));
    }

    private static PackageManagerException OutsideOfRepository(PackageSpec spec)
    {
        return new PackageManagerException($"'{spec.Raw}' leads out of the repository of the package that declares it");
    }

    /// <summary>The repository of a package that is requested by its registry name: the one it was locked with, or the one in the index.</summary>
    private async Task<PackageSpec> RepositoryOfAsync(DependencyRequest request)
    {
        if (!options.IsUpdated(request.Name) && lockfile?.Find(request.Name) is { Source: { } source } entry && entry.Spec == request.Spec.Raw)
        {
            var locked = PackageSpec.Parse(source);
            if (locked.Kind == SpecKind.Git) return locked;
        }

        return await Registry.FindAsync(request.Spec, options.NoRegistryCache, options.Offline);
    }

    /// <summary>
    /// Resolves a package in <paramref name="repository"/> to the commit it is locked at, to
    /// <paramref name="commit"/> when that is given, or else to what its ref stands for now.
    /// </summary>
    private async Task<ResolvedPackage> ResolveGitAsync(DependencyRequest request, PackageSpec repository, string? commit = null)
    {
        var entry = LockedEntryOf(request, repository);
        if (commit != null && entry?.Commit != commit) entry = null;
        if (entry == null && options.Frozen) throw Outdated(request);

        var version = entry?.Version;
        commit ??= entry?.Commit;
        if (commit == null) (commit, version) = await _fetcher.FindCommitAsync(repository, options.Offline);

        var directory = await _fetcher.EnsurePackageAsync(repository, commit, options.Offline);
        var manifest = PackageManifest.Load(directory);
        var package = new LockedPackage
        {
            Name = request.Name,
            Spec = request.Spec.Raw,
            Source = request.Spec.Kind == SpecKind.Alias ? repository.Raw : null,
            Resolved = $"{repository.Host}:{repository.Owner}/{repository.Repo}",
            Commit = commit,
            Version = version,
            Integrity = VerifiedIntegrity(repository, commit, directory, entry),
            Subdir = NebraHome.NormalizeSubdir(repository.Subdir),
        };
        return new ResolvedPackage(package, request.Spec, new DependencyOrigin(directory, repository, commit), manifest);
    }

    /// <summary>
    /// The entry that pins <paramref name="request"/>, or <c>null</c> when the lockfile has none
    /// for the way the dependency is declared now. Nebra 0.5.25 and earlier locked a registry
    /// package under the specifier of its repository, which is accepted as well.
    /// </summary>
    private LockedPackage? LockedEntryOf(DependencyRequest request, PackageSpec repository)
    {
        if (options.IsUpdated(request.Name) || lockfile?.Find(request.Name) is not { IsLocal: false } entry) return null;

        var isRequested = entry.Spec == request.Spec.Raw || (entry.Source == null && entry.Spec == repository.Raw);
        return isRequested && NebraHome.NormalizeSubdir(entry.Subdir) == NebraHome.NormalizeSubdir(repository.Subdir) ? entry : null;
    }

    private static PackageManagerException Outdated(DependencyRequest request)
    {
        return new PackageManagerException(
            $"{Lockfile.FileName} is out of date, it does not pin '{request.Spec.Raw}'. Run `nebra install` without --frozen and commit the lockfile.");
    }

    /// <summary>
    /// The integrity of the package in <paramref name="directory"/>, after checking that it is
    /// what <paramref name="entry"/> locked and that nobody changed the files in the store.
    /// </summary>
    private static string VerifiedIntegrity(PackageSpec repository, string commit, string directory, LockedPackage? entry)
    {
        var fetched = GitFetcher.FetchedIntegrity(directory);
        var locked = entry?.Integrity is null or "" or GitFetcher.IntegrityOfNothing ? fetched : entry.Integrity;
        if (locked != fetched && !WasExtractedBelowItsSubdir(repository, commit))
        {
            throw new PackageManagerException(
                $"integrity mismatch at commit {commit[..8]}: {Lockfile.FileName} has {locked}, the store {fetched}. {PruneHint(repository)}");
        }

        if (GitFetcher.ComputeIntegrity(directory) != fetched)
        {
            throw new PackageManagerException($"integrity mismatch: the files in '{directory}' were changed after they were fetched. {PruneHint(repository)}");
        }

        return fetched;
    }

    private static string PruneHint(PackageSpec repository)
    {
        return $"Run `nebra pm prune {repository.RepositoryAddress}` to fetch it again.";
    }

    /// <summary>
    /// Whether an earlier install stored this package from a subdirectory the way versions before
    /// the fix did: the whole commit's path, with the package below a folder of the subdirectory's
    /// name. A lockfile written then hashed that tree, so its integrity cannot match the package's
    /// own files and is replaced rather than reported.
    /// </summary>
    private static bool WasExtractedBelowItsSubdir(PackageSpec repository, string commit)
    {
        if (NebraHome.NormalizeSubdir(repository.Subdir) is not { } subdir) return false;
        return Directory.Exists(Path.Combine(NebraHome.PackagePath(repository.Host!, repository.Owner!, repository.Repo!, commit), subdir));
    }

    /// <summary>
    /// The lockfile for <paramref name="packages"/>. Development dependencies that are left out
    /// of this install keep their entries, and with <c>--frozen</c> nothing else may be left over.
    /// </summary>
    private Lockfile LockfileOf(List<ResolvedPackage> packages, List<DependencyRequest> excluded)
    {
        var resolved = packages.Select(package => package.Name).ToHashSet(StringComparer.Ordinal);
        var kept = lockfile?.Reachable(excluded.Select(request => request.Name)) ?? [];
        if (options.Frozen && lockfile != null)
        {
            if (excluded.Find(request => lockfile.Find(request.Name) == null) is { } missing) throw Outdated(missing);
            if (lockfile.Packages.Find(entry => !resolved.Contains(entry.Name) && !kept.Contains(entry.Name)) is { } leftover)
            {
                throw new PackageManagerException(
                    $"{Lockfile.FileName} is out of date, nothing depends on '{leftover.Name}' anymore. Run `nebra install` without --frozen and commit the lockfile.");
            }
        }

        var unchanged = lockfile?.Packages.Where(entry => kept.Contains(entry.Name) && !resolved.Contains(entry.Name)) ?? [];
        return new Lockfile { Packages = [.. packages.Select(package => package.Entry), .. unchanged] };
    }
}
