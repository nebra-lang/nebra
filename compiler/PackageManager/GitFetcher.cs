using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;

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

    private readonly HashSet<string> _refreshed = new(StringComparer.Ordinal);

    /// <summary>
    /// Ensures a bare clone exists in the cache and is up to date, fetching it once at most.
    /// Returns the bare-clone path. In <paramref name="offline"/> mode the cache is used exactly as
    /// it stands: an entry that is there is neither refreshed nor re-cloned, and one that is
    /// missing is an error rather than a silent network fetch.
    /// </summary>
    public async Task<string> EnsureBareCloneAsync(PackageSpec spec, bool offline = false)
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

        if (isCached) await FetchAsync(barePath, spec);
        else await CloneAsync(barePath, spec);

        _refreshed.Add(barePath);
        return barePath;
    }

    private static async Task FetchAsync(string barePath, PackageSpec spec)
    {
        var (exitCode, _, errors) = await GitRunner.RunAsync(barePath, ["fetch", "--quiet", "--prune", "origin", .. MirrorRefspecs]);
        if (exitCode != 0) throw new PackageManagerException($"git fetch failed for {spec.CloneUrl}: {errors.Trim()}");

        if (string.IsNullOrEmpty(spec.Ref)) await FollowDefaultBranchAsync(barePath);
    }

    private static async Task CloneAsync(string barePath, PackageSpec spec)
    {
        if (Directory.Exists(barePath)) Directory.Delete(barePath, recursive: true);
        Directory.CreateDirectory(Path.GetDirectoryName(barePath)!);

        var (exitCode, _, errors) = await GitRunner.RunAsync(null, "clone", "--bare", "--quiet", "--", spec.CloneUrl!, barePath);
        if (exitCode != 0) throw new PackageManagerException($"git clone failed for {spec.CloneUrl}: {errors.Trim()}");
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
        if (Directory.Exists(storePath) && Directory.EnumerateFileSystemEntries(storePath).Any()) return storePath;

        var barePath = NebraHome.BareClonePath(spec.Host!, spec.Owner!, spec.Repo!);
        if (!Directory.Exists(barePath) || !await CommitExistsAsync(barePath, commit))
        {
            barePath = await EnsureBareCloneAsync(spec, offline);
            if (!offline && !await CommitExistsAsync(barePath, commit))
                await GitRunner.RunAsync(barePath, "fetch", "--quiet", "origin", commit);
            if (!await CommitExistsAsync(barePath, commit))
                throw new PackageManagerException(offline
                    ? $"offline mode: commit {commit[..8]} of {spec.CloneUrl} is not in the cache"
                    : $"commit {commit[..8]} is no longer in {spec.CloneUrl}. Run `nebra pm update` with the name of the package to move to another one.");
        }

        await EnsureSnapshotAsync(barePath, commit, storePath, spec.Subdir);
        await File.WriteAllTextAsync(IntegrityPath(storePath), ComputeIntegrity(storePath));
        return storePath;
    }

    /// <summary>
    /// The integrity <paramref name="storePath"/> had when it was fetched. Install scripts may
    /// have changed the files since, which makes it no other package.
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
    /// Extracts a commit snapshot from the bare clone into <paramref name="destDir"/>. With a
    /// <paramref name="subdir"/>, only that directory's tree is archived, so its contents land in
    /// <paramref name="destDir"/> itself rather than below a folder of the subdirectory's name.
    /// Idempotent by default - if the destination already exists and is non-empty,
    /// returns immediately. Pass <paramref name="forceFresh"/> to wipe the destination
    /// first (used by <c>nebra create</c> so the target staging dir always reflects the
    /// just-fetched commit, never a leftover from a prior run).
    /// </summary>
    public async Task EnsureSnapshotAsync(string barePath, string commit, string destDir, string? subdir = null, bool forceFresh = false)
    {
        if (forceFresh && Directory.Exists(destDir))
        {
            try { Directory.Delete(destDir, recursive: true); } catch { /* best effort */ }
        }

        if (!forceFresh && Directory.Exists(destDir) && Directory.EnumerateFileSystemEntries(destDir).Any())
            return;

        Directory.CreateDirectory(NebraHome.TmpRoot);
        var tarPath = Path.Combine(NebraHome.TmpRoot, $"nebra-{Guid.NewGuid():N}.tar");
        var stageDir = Path.Combine(NebraHome.TmpRoot, $"nebra-stage-{Guid.NewGuid():N}");

        try
        {
            var tree = NebraHome.NormalizeSubdir(subdir) is { } folder ? $"{commit}:{folder}" : commit;
            var args = new List<string> { "archive", "--format=tar", "-o", tarPath, tree };

            var (ec, _, err) = await GitRunner.RunAsync(barePath, args.ToArray());
            if (ec != 0) throw new PackageManagerException($"git archive failed: {err.Trim()}");

            Directory.CreateDirectory(stageDir);
            Extract(tarPath, stageDir);

            // Move into destination atomically. If destDir exists (empty), place contents into it.
            var destParent = Path.GetDirectoryName(destDir)!;
            Directory.CreateDirectory(destParent);

            if (Directory.Exists(destDir))
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(stageDir))
                {
                    var targetPath = Path.Combine(destDir, Path.GetFileName(entry));
                    if (Directory.Exists(entry)) MoveDirectory(entry, targetPath);
                    else MoveOrCopyFile(entry, targetPath);
                }
            }
            else
            {
                try
                {
                    Directory.Move(stageDir, destDir);
                    stageDir = null!;
                }
                catch (IOException)
                {
                    CopyDirectoryContents(stageDir, destDir);
                }
            }
        }
        finally
        {
            try { if (File.Exists(tarPath)) File.Delete(tarPath); } catch { }
            try { if (stageDir != null && Directory.Exists(stageDir)) Directory.Delete(stageDir, recursive: true); } catch { }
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

            using var fs = File.OpenRead(f);
            int read;
            while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
                sha.TransformBlock(buffer, 0, read, null, 0);
            sha.TransformBlock([0], 0, 1, null, 0);
        }

        sha.TransformFinalBlock([], 0, 0);
        return "sha256-" + Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    private static void MoveDirectory(string source, string target)
    {
        if (!Directory.Exists(target))
        {
            try
            {
                Directory.Move(source, target);
                return;
            }
            catch (IOException)
            {
                Directory.CreateDirectory(target);
            }
        }
        foreach (var dir in Directory.GetDirectories(source))
        {
            var name = Path.GetFileName(dir);
            MoveDirectory(dir, Path.Combine(target, name));
        }
        foreach (var file in Directory.GetFiles(source))
        {
            var name = Path.GetFileName(file);
            MoveOrCopyFile(file, Path.Combine(target, name));
        }
        try { Directory.Delete(source, recursive: false); } catch { }
    }

    private static void MoveOrCopyFile(string source, string target)
    {
        try
        {
            File.Move(source, target, overwrite: true);
        }
        catch (IOException)
        {
            File.Copy(source, target, overwrite: true);
            try { File.Delete(source); } catch { }
        }
    }

    private static void CopyDirectoryContents(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var dir in Directory.GetDirectories(source))
        {
            CopyDirectoryContents(dir, Path.Combine(target, Path.GetFileName(dir)));
        }
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        }
    }
}
