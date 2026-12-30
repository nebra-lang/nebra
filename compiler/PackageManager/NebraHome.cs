using System.Text;

namespace Nebra.PackageManager;

/// <summary>
/// Resolves the per-user Nebra home directory and its well-known subpaths (store, cache, tmp).
/// Can be overridden via the <c>NEBRA_HOME</c> environment variable.
/// </summary>
public static class NebraHome
{
    /// <summary>
    /// Root directory for per-user Nebra data. Defaults to <c>~/.nebra</c>.
    /// </summary>
    public static string Root
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("NEBRA_HOME");
            if (!string.IsNullOrWhiteSpace(env))
                return Path.GetFullPath(env);
            var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(user, ".nebra");
        }
    }

    /// <summary>Content-addressed package store.</summary>
    public static string StoreRoot => Path.Combine(Root, "store");

    /// <summary>Shared caches (git, registry, resolver).</summary>
    public static string CacheRoot => Path.Combine(Root, "cache");

    /// <summary>Bare git clones, reused across installs.</summary>
    public static string GitCacheRoot => Path.Combine(CacheRoot, "git");

    /// <summary>Where Nebra 0.5.25 and earlier staged extractions. What they left there is only pruned.</summary>
    public static string TmpRoot => Path.Combine(Root, "tmp");

    /// <summary>The files several <c>nebra</c> at once lock, see <see cref="HomeLock"/>.</summary>
    public static string LockRoot => Path.Combine(Root, "lock");

    /// <summary>
    /// Returns the store path for a specific package commit. A package living in a subdirectory of
    /// its repository gets a path of its own, <c>&lt;commit&gt;@&lt;subdir&gt;</c>, so packages from one
    /// repository and commit do not overwrite each other. <paramref name="owner"/> may hold the
    /// nested groups of a repository, separated by slashes.
    /// </summary>
    public static string PackagePath(string host, string owner, string repo, string commit, string? subdir = null)
    {
        var folder = NormalizeSubdir(subdir);
        var snapshot = folder == null ? commit : $"{commit}@{folder}";
        return Path.Combine(StoreRoot, SafeSegment(host), SafePath(owner), SafeSegment(repo), SafeSegment(snapshot));
    }

    /// <summary>A repository subdirectory without leading or trailing slashes, or <c>null</c> for the root.</summary>
    public static string? NormalizeSubdir(string? subdir)
    {
        var trimmed = subdir?.Replace('\\', '/').Trim('/');
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    /// <summary>
    /// Returns the bare-clone path for a repo in the git cache.
    /// </summary>
    public static string BareClonePath(string host, string owner, string repo)
    {
        return Path.Combine(GitCacheRoot, SafeSegment(host), SafePath(owner), SafeSegment(repo) + ".git");
    }

    /// <summary>One directory for every part of <paramref name="path"/>, such as the nested groups of a repository.</summary>
    private static string SafePath(string path)
    {
        return Path.Combine(path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(SafeSegment).ToArray());
    }

    /// <summary>
    /// A directory name for <paramref name="text"/> that no other text shares and that cannot lead
    /// out of its parent: everything but letters, digits and a few signs is percent-encoded, and
    /// so are the dots of a name consisting of nothing else.
    /// </summary>
    private static string SafeSegment(string text)
    {
        var onlyDots = text.All(character => character == '.');
        var segment = new StringBuilder();
        foreach (var value in Encoding.UTF8.GetBytes(text))
        {
            var character = (char)value;
            var isPlain = char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '@' || (character == '.' && !onlyDots);
            segment.Append(isPlain ? character.ToString() : $"%{value:X2}");
        }

        return segment.ToString();
    }
}
