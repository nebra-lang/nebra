using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using Nebra.Runtime;

namespace Nebra.PackageManager;

/// <summary>
/// Bridges the bare-clone cache, the content-addressed store, and <see cref="GitRunner"/>.
/// Responsible for fetching, ref resolution, snapshot extraction and integrity hashing.
/// </summary>
public sealed class GitFetcher
{
    /// <summary>
    /// Refspecs that make a cache entry mirror the branches and tags of its remote, those moved or
    /// deleted since the last fetch included. <c>git clone --bare</c> configures none, and a fetch
    /// without one updates nothing while still exiting successfully.
    /// </summary>
    private static readonly string[] MirrorRefspecs = ["+refs/heads/*:refs/heads/*", "+refs/tags/*:refs/tags/*"];

    /// <summary>Keeps git from tidying up a repository in the background, where no lock of Nebra covers it.</summary>
    private static readonly string[] InForeground = ["-c", "gc.autoDetach=false", "-c", "maintenance.autoDetach=false"];

    private const string UnfinishedMark = ".unfinished-";

    private readonly HashSet<string> _refreshed = new(StringComparer.Ordinal);

    /// <summary>
    /// The commit <paramref name="spec"/> stands for now, and the version when that is a tag of one.
    /// In <paramref name="offline"/> mode the cached clone is used exactly as it stands.
    /// </summary>
    public async Task<(string Commit, string? Version)> FindCommitAsync(PackageSpec spec, bool offline = false)
    {
        using var repository = await HomeLock.ForRepositoryAsync(spec);
        return await ResolveSpecAsync(await EnsureBareCloneAsync(spec, offline), spec);
    }

    /// <summary>Puts the files <paramref name="spec"/> stands for now into <paramref name="directory"/>, which must not exist yet.</summary>
    public async Task ExportAsync(PackageSpec spec, string directory, bool offline = false)
    {
        using var repository = await HomeLock.ForRepositoryAsync(spec);
        var barePath = await EnsureBareCloneAsync(spec, offline);
        var (commit, _) = await ResolveSpecAsync(barePath, spec);
        await EnsureSnapshotAsync(barePath, commit, directory, spec.Subdir);
    }

    /// <summary>
    /// Ensures a bare clone exists in the cache and is up to date, fetching it once at most.
    /// Returns the bare-clone path. In <paramref name="offline"/> mode the cache is used exactly as
    /// it stands: an entry that is there is neither refreshed nor re-cloned, and one that is
    /// missing is an error rather than a silent network fetch.
    /// </summary>
    private async Task<string> EnsureBareCloneAsync(PackageSpec spec, bool offline)
    {
        if (spec.Kind != SpecKind.Git)
            throw new InvalidOperationException("EnsureBareCloneAsync requires a git spec");

        var barePath = NebraHome.BareClonePath(spec.Host!, spec.Owner!, spec.Repo!);
        if (_refreshed.Contains(barePath)) return barePath;

        var isCached = await IsCloneOfAsync(barePath, spec.CloneUrl!);
        if (offline)
        {
            if (isCached) return barePath;
            throw new PackageManagerException(
                $"offline mode: {spec.CloneUrl} is not in the cache, so it cannot be fetched");
        }

        if (isCached && !WasInterrupted(barePath)) await FetchAsync(barePath, spec);
        else await CloneAsync(barePath, spec);

        _refreshed.Add(barePath);
        return barePath;
    }

    private static async Task FetchAsync(string barePath, PackageSpec spec)
    {
        var (exitCode, _, errors) = await GitRunner.RunAsync(barePath, [.. InForeground, "fetch", "--quiet", "--prune", "origin", .. MirrorRefspecs]);
        if (exitCode != 0) throw new PackageManagerException($"git fetch failed for {spec.CloneUrl}: {errors.Trim()}");

        if (string.IsNullOrEmpty(spec.Ref)) await FollowDefaultBranchAsync(barePath);
    }

    /// <summary>
    /// Clones next to the cache entry and replaces it once the clone is complete, so one that is
    /// interrupted leaves no half of an entry behind.
    /// </summary>
    private static async Task CloneAsync(string barePath, PackageSpec spec)
    {
        DeleteUnfinished(barePath);
        Directory.CreateDirectory(Path.GetDirectoryName(barePath)!);

        var unfinished = UnfinishedPath(barePath);
        try
        {
            var (exitCode, _, errors) = await GitRunner.RunAsync(null, "clone", "--bare", "--quiet", "--", spec.CloneUrl!, unfinished);
            if (exitCode != 0) throw new PackageManagerException($"git clone failed for {spec.CloneUrl}: {errors.Trim()}");

            if (Directory.Exists(barePath)) Directory.Delete(barePath, recursive: true);
            Directory.Move(unfinished, barePath);
        }
        finally
        {
            DeleteUnfinished(barePath);
        }
    }

    /// <summary>
    /// Whether git was stopped while it changed the cache entry at <paramref name="barePath"/>. The
    /// lock files it leaves then would make every later fetch fail.
    /// </summary>
    private static bool WasInterrupted(string barePath)
    {
        return Directory.EnumerateFiles(barePath, "*.lock", SearchOption.AllDirectories).Any();
    }

    /// <summary>A path next to <paramref name="path"/>, on the same volume, for what is moved there when it is complete.</summary>
    private static string UnfinishedPath(string path) => $"{path}{UnfinishedMark}{Guid.NewGuid():N}";

    /// <summary>Deletes what was not completed for <paramref name="path"/>, in this run or in one that was killed.</summary>
    private static void DeleteUnfinished(string path)
    {
        var parent = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(parent)) return;

        foreach (var directory in Directory.GetDirectories(parent, Path.GetFileName(path) + UnfinishedMark + "*"))
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Whether the cache entry at <paramref name="barePath"/> exists and was cloned from <paramref name="cloneUrl"/>.</summary>
    private static async Task<bool> IsCloneOfAsync(string barePath, string cloneUrl)
    {
        if (!File.Exists(Path.Combine(barePath, "HEAD"))) return false;

        var (exitCode, origin, _) = await GitRunner.RunAsync(barePath, "config", "--get", "remote.origin.url");
        return exitCode == 0 && origin.Trim() == cloneUrl;
    }

    /// <summary>Points the HEAD of a cache entry to the branch the remote uses by default now, which a fetch does not do.</summary>
    private static async Task FollowDefaultBranchAsync(string barePath)
    {
        const string prefix = "ref: ";

        var (exitCode, output, _) = await GitRunner.RunAsync(barePath, "ls-remote", "--symref", "origin", "HEAD");
        var line = output.Split('\n').FirstOrDefault(candidate => candidate.StartsWith(prefix, StringComparison.Ordinal));
        if (exitCode != 0 || line == null) return;

        await GitRunner.RunAsync(barePath, "symbolic-ref", "HEAD", line[prefix.Length..].Split('\t')[0]);
    }

    /// <summary>
    /// The directory in the store holding <paramref name="commit"/> of the package
    /// <paramref name="spec"/> names. What the store lacks is taken from the cached clone, and only
    /// a commit that is not in there either is fetched.
    /// </summary>
    public async Task<string> EnsurePackageAsync(PackageSpec spec, string commit, bool offline = false)
    {
        var storePath = NebraHome.PackagePath(spec.Host!, spec.Owner!, spec.Repo!, commit, spec.Subdir);
        if (IsFetched(storePath)) return storePath;

        using var repository = await HomeLock.ForRepositoryAsync(spec);
        if (IsFetched(storePath)) return storePath;

        var barePath = NebraHome.BareClonePath(spec.Host!, spec.Owner!, spec.Repo!);
        if (!Directory.Exists(barePath) || !await CommitExistsAsync(barePath, commit))
        {
            barePath = await EnsureBareCloneAsync(spec, offline);
            if (!offline && !await CommitExistsAsync(barePath, commit))
                await GitRunner.RunAsync(barePath, [.. InForeground, "fetch", "--quiet", "origin", commit]);
            if (!await CommitExistsAsync(barePath, commit))
                throw new PackageManagerException(offline
                    ? $"offline mode: commit {commit[..8]} of {spec.CloneUrl} is not in the cache"
                    : $"commit {commit[..8]} is no longer in {spec.CloneUrl}. Run `nebra pm update` with the name of the package to move to another one.");
        }

        ModulesDirectory.Delete(storePath);
        await EnsureSnapshotAsync(barePath, commit, storePath, spec.Subdir, recordsIntegrity: true);
        return storePath;
    }

    /// <summary>
    /// Whether the store has the package at <paramref name="storePath"/> as it was fetched. Nebra
    /// 0.5.25 and earlier ran install scripts in the store and recorded nothing about it, so what
    /// they left of a package with scripts is fetched again.
    /// </summary>
    private static bool IsFetched(string storePath)
    {
        return HasFiles(storePath) && (File.Exists(IntegrityPath(storePath)) || !PackageManifest.HasInstallScripts(PackageManifest.Load(storePath)));
    }

    private static bool HasFiles(string directory)
    {
        return Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any();
    }

    /// <summary>
    /// The integrity <paramref name="storePath"/> had when it was fetched, for what Nebra 0.5.25 and
    /// earlier put there the one it has now.
    /// </summary>
    public static string FetchedIntegrity(string storePath)
    {
        var recorded = IntegrityPath(storePath);
        return File.Exists(recorded) ? File.ReadAllText(recorded).Trim() : ComputeIntegrity(storePath);
    }

    /// <summary>
    /// The integrity of no files at all, which Nebra 0.5.25 and earlier recorded for every package
    /// that writes its output next to its sources.
    /// </summary>
    public const string IntegrityOfNothing = "sha256-e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    private static string IntegrityPath(string storePath) => storePath + ".integrity";

    /// <summary>
    /// The commit the ref of <paramref name="spec"/> stands for in the cached clone, and the
    /// version when that is a tag of one. A range picks the highest version among the tags. A
    /// plain version is looked up as it is written first and with or without its <c>v</c> next.
    /// </summary>
    public async Task<(string Commit, string? Version)> ResolveSpecAsync(string barePath, PackageSpec spec)
    {
        if (string.IsNullOrEmpty(spec.Ref)) return (await ResolveDefaultBranchAsync(barePath), null);
        if (!SemVerRange.TryParse(spec.Ref, out var range)) return (await ResolveRefAsync(barePath, spec.Ref), null);

        if (range!.IsLiteral)
        {
            var other = spec.Ref[0] is 'v' or 'V' ? spec.Ref[1..] : "v" + spec.Ref;
            foreach (var name in new[] { spec.Ref, other })
            {
                if (await FindRefAsync(barePath, name) is { } commit)
                    return (commit, SemVer.TryParse(name, out _) ? name : null);
            }
        }

        var versions = (await ListTagsAsync(barePath)).Select(tag => SemVer.TryParse(tag, out var version) ? version : null).OfType<SemVer>();
        var best = range.PickBest(versions)
                   ?? throw new PackageManagerException($"no tag of {spec.CloneUrl} matches '{spec.Ref}'");
        return (await ResolveRefAsync(barePath, "refs/tags/" + best.Raw), best.Raw);
    }

    /// <summary>
    /// Reports whether <paramref name="commit"/> is present in the bare clone. Used to turn a
    /// stale cache into a clear error instead of a confusing failure further down the line.
    /// </summary>
    public static async Task<bool> CommitExistsAsync(string barePath, string commit)
    {
        var (ec, _, _) = await GitRunner.RunAsync(barePath, "cat-file", "-e", commit + "^{commit}");
        return ec == 0;
    }

    /// <summary>
    /// Returns the list of tags as reported by <c>git tag --list</c>.
    /// </summary>
    public async Task<List<string>> ListTagsAsync(string barePath)
    {
        var (ec, @out, err) = await GitRunner.RunAsync(barePath, "tag", "--list");
        if (ec != 0) throw new PackageManagerException($"git tag --list failed: {err.Trim()}");
        return @out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    /// <summary>
    /// Resolves a ref string (tag / branch / short SHA / full SHA) to a full commit SHA.
    /// </summary>
    public async Task<string> ResolveRefAsync(string barePath, string @ref)
    {
        return await FindRefAsync(barePath, @ref) ?? throw new PackageManagerException($"cannot resolve ref '{@ref}'");
    }

    private static async Task<string?> FindRefAsync(string barePath, string name)
    {
        foreach (var candidate in new[] { name, "refs/tags/" + name, "refs/heads/" + name })
        {
            var (exitCode, output, _) = await GitRunner.RunAsync(barePath, "rev-parse", "--verify", candidate + "^{commit}");
            if (exitCode == 0) return output.Trim();
        }

        return null;
    }

    /// <summary>
    /// Returns the commit of the default branch, which the HEAD of the bare clone points to.
    /// </summary>
    public async Task<string> ResolveDefaultBranchAsync(string barePath)
    {
        var (ec, @out, _) = await GitRunner.RunAsync(barePath, "rev-parse", "--verify", "HEAD^{commit}");
        if (ec == 0) return @out.Trim();

        foreach (var candidate in new[] { "main", "master" })
        {
            (ec, @out, _) = await GitRunner.RunAsync(barePath, "rev-parse", "--verify", "refs/heads/" + candidate + "^{commit}");
            if (ec == 0) return @out.Trim();
        }
        throw new PackageManagerException("cannot determine default branch");
    }

    /// <summary>
    /// Extracts a commit snapshot from the bare clone into <paramref name="destDir"/>, unless that
    /// has files already. With a <paramref name="subdir"/>, only that directory's tree is archived,
    /// so its contents land in <paramref name="destDir"/> itself rather than below a folder of the
    /// subdirectory's name. The directory appears with everything in it, after its integrity was
    /// written next to it when <paramref name="recordsIntegrity"/> is set.
    /// </summary>
    public async Task EnsureSnapshotAsync(string barePath, string commit, string destDir, string? subdir = null, bool recordsIntegrity = false)
    {
        if (HasFiles(destDir)) return;

        DeleteUnfinished(destDir);
        var unfinished = UnfinishedPath(destDir);
        try
        {
            var archive = Path.Combine(unfinished, "archive.tar");
            var files = Path.Combine(unfinished, "files");
            Directory.CreateDirectory(files);

            var tree = NebraHome.NormalizeSubdir(subdir) is { } folder ? $"{commit}:{folder}" : commit;
            var (exitCode, _, errors) = await GitRunner.RunAsync(barePath, "archive", "--format=tar", "-o", archive, tree);
            if (exitCode != 0) throw new PackageManagerException($"git archive failed: {errors.Trim()}");

            Extract(archive, files);
            if (recordsIntegrity) await File.WriteAllTextAsync(IntegrityPath(destDir), ComputeIntegrity(files));
            if (Directory.Exists(destDir)) Directory.Delete(destDir);
            Directory.Move(files, destDir);
        }
        finally
        {
            DeleteUnfinished(destDir);
        }
    }

    /// <summary>Extracts an archive, and refuses one with files or links that lead out of <paramref name="directory"/>.</summary>
    private static void Extract(string archive, string directory)
    {
        try
        {
            TarFile.ExtractToDirectory(archive, directory, overwriteFiles: true);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            throw new PackageManagerException($"the package cannot be extracted: {exception.Message}");
        }
    }

    /// <summary>
    /// Computes a deterministic SHA-256 over the package contents: relative paths in sorted order
    /// followed by file bytes. Prefixed with <c>sha256-</c>. The package's own installed packages,
    /// its build output and <c>.git</c> are not its contents, and linked directories are not
    /// followed: a local package that holds a project depending on it links back to itself. Output
    /// written next to the sources cannot be told apart from them and counts.
    /// </summary>
    public static string ComputeIntegrity(string root)
    {
        using var sha = SHA256.Create();
        var output = PackageManifest.Load(root)?.Output;
        var contents = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        var skipped = new[] { ".git", string.IsNullOrWhiteSpace(output) ? "out" : output }
            .Select(directory => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, directory))) + Path.DirectorySeparatorChar)
            .Where(directory => directory != contents && directory.StartsWith(contents, StringComparison.Ordinal))
            .ToList();
        var files = InstalledPackages.EnumerateFilesSafely(root, "*")
            .Where(file => !skipped.Any(directory => Path.GetFullPath(file).StartsWith(directory, StringComparison.Ordinal)))
            .OrderBy(p => p.Replace('\\', '/'), StringComparer.Ordinal)
            .ToArray();

        var buffer = new byte[81920];
        foreach (var f in files)
        {
            var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
            var relBytes = Encoding.UTF8.GetBytes(rel + "\0");
            sha.TransformBlock(relBytes, 0, relBytes.Length, null, 0);

            using var fs = Contents(f);
            int read;
            while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
                sha.TransformBlock(buffer, 0, read, null, 0);
            sha.TransformBlock([0], 0, 1, null, 0);
        }

        sha.TransformFinalBlock([], 0, 0);
        return "sha256-" + Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    /// <summary>What is in <paramref name="file"/>, for a link that leads to nothing the path it names.</summary>
    private static Stream Contents(string file)
    {
        return DirectoryTree.LeadsNowhere(file) ? new MemoryStream(Encoding.UTF8.GetBytes(new FileInfo(file).LinkTarget!)) : File.OpenRead(file);
    }
}
