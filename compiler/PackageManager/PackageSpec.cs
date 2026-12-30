using System.Text.RegularExpressions;

namespace Nebra.PackageManager;

public enum SpecKind
{
    /// <summary>Bare name (optionally with range), resolved via the alias index.</summary>
    Alias,
    /// <summary>Git repository, either host-shortcut or full URL.</summary>
    Git,
    /// <summary>Local filesystem path.</summary>
    File
}

/// <summary>
/// Dependency source descriptor. Produced by <see cref="Parse"/> (string form) or
/// <see cref="FromValue"/> (TOML scalar/table form).
/// </summary>
public sealed record PackageSpec
{
    /// <summary>What a specifier of a local directory starts with.</summary>
    public const string FilePrefix = "file:";

    public SpecKind Kind { get; init; }
    public string Raw { get; init; } = "";

    // Alias
    public string? AliasName { get; init; }
    public string? AliasRange { get; init; }

    // Git
    public string? Host { get; init; }

    /// <summary>What leads to the repository on its host: the owner, with nested groups separated by slashes, or nothing.</summary>
    public string? Owner { get; init; }
    public string? Repo { get; init; }
    public string? CloneUrl { get; init; }
    public string? Ref { get; init; }
    public string? Subdir { get; init; }

    // File
    public string? Path { get; init; }

    /// <summary>
    /// Stable identifier usable as a store-path root. Host+owner+repo for git,
    /// &quot;file&quot;+absolute path for file, &quot;alias&quot;+name for unresolved aliases.
    /// </summary>
    public string Identity()
    {
        return Kind switch
        {
            SpecKind.Git => $"{Host}/{Owner}/{Repo}",
            SpecKind.File => FilePrefix + Path,
            SpecKind.Alias => "alias:" + AliasName,
            _ => Raw
        };
    }

    /// <summary>
    /// Whether <paramref name="other"/> names the same package, whatever version it asks for. The address
    /// of a repository can be written in several ways: <c>github:owner/repo</c>, <c>https://github.com/owner/repo.git</c>
    /// and <c>git@github.com:owner/repo</c> are the same one.
    /// </summary>
    internal bool IsSamePackageAs(PackageSpec other)
    {
        if (Kind != SpecKind.Git || other.Kind != SpecKind.Git) return Identity() == other.Identity();

        return string.Equals(RepositoryPath, other.RepositoryPath, StringComparison.OrdinalIgnoreCase)
            && NebraHome.NormalizeSubdir(Subdir) == NebraHome.NormalizeSubdir(other.Subdir);
    }

    private string RepositoryPath => $"{HostNameOf(Host!)}/{Owner}/{Repo}";

    /// <summary>The shortest specifier of the repository, without ref and subdirectory.</summary>
    internal string RepositoryAddress => IsKnownHostShortcut(Host!) ? $"{Host}:{Owner}/{Repo}" : CloneUrl!;

    public override string ToString() => Raw;

    /// <summary>
    /// Parses a string specifier. Supported forms:
    ///   github:owner/repo[@ref]    gh:owner/repo[@ref]        gitlab:owner/repo[@ref]
    ///   bitbucket:owner/repo[@ref] codeberg:owner/repo[@ref]  sr.ht:~user/repo[@ref]
    ///   https://host/path/repo(.git)?[#ref]   git+https://...   git+ssh://...
    ///   git@host:path/repo.git[#ref]
    ///   file:../path
    ///   name[@range]               (bare specifier; resolved via alias index later)
    /// </summary>
    public static PackageSpec Parse(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            throw new PackageManagerException("empty package specifier");
        var s = input.Trim();

        if (s.Equals(FilePrefix, StringComparison.OrdinalIgnoreCase))
            throw new PackageManagerException($"'{input}' needs the path of a directory, such as 'file:../library'");

        if (s.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase))
            return new PackageSpec { Kind = SpecKind.File, Raw = input, Path = s[FilePrefix.Length..] };

        if (s.StartsWith("git+", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("git://", StringComparison.OrdinalIgnoreCase) ||
            ScpAddress.IsMatch(s))
        {
            return ParseUrl(input, s);
        }

        if (LooksLikePath(s))
            throw new PackageManagerException($"'{input}' is a path; write 'file:{s}' to depend on a local directory");

        var colon = s.IndexOf(':');
        if (colon > 0)
        {
            var scheme = s[..colon].ToLowerInvariant();
            if (IsKnownHostShortcut(scheme))
                return ParseHostShortcut(input, scheme, s[(colon + 1)..]);
        }

        return ParseAlias(input, s);
    }

    /// <summary>Whether <paramref name="specifier"/> is written the way a path is, and no other specifier can be.</summary>
    public static bool LooksLikePath(string specifier)
    {
        var path = specifier.Replace('\\', '/');
        return path is "." or ".." || path.StartsWith("./", StringComparison.Ordinal) || path.StartsWith("../", StringComparison.Ordinal)
               || path.StartsWith("~/", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(path);
    }

    /// <summary>
    /// Parses a TOML value (string or dictionary) into a spec. Supports both the
    /// string form and the <c>{ git = &quot;...&quot;, tag = &quot;v1&quot;, subdir = &quot;...&quot; }</c> object form.
    /// </summary>
    public static PackageSpec FromValue(object? value)
    {
        if (value is string str) return Parse(str);

        if (value is IDictionary<string, object?> dict)
            return FromDict(dict);

        if (value is System.Collections.IDictionary idict)
        {
            var converted = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (System.Collections.DictionaryEntry entry in idict)
                converted[entry.Key.ToString() ?? ""] = entry.Value;
            return FromDict(converted);
        }

        throw new PackageManagerException("expected a specifier such as \"github:owner/repo@v1\" or a table such as { git = \"...\", tag = \"v1\" }");
    }

    /// <summary>Every field the table form of a dependency understands.</summary>
    internal static readonly IReadOnlySet<string> TableFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "path", "file", "git", "url", "repository", "tag", "branch", "commit", "rev", "ref", "version", "range",
        "subdir", "directory", "path_in_repo", "name", "alias",
    };

    private static PackageSpec FromDict(IDictionary<string, object?> dict)
    {
        string? Get(params string[] keys)
        {
            foreach (var k in keys)
                if (dict.TryGetValue(k, out var v) && v?.ToString() is { Length: > 0 } text) return text;
            return null;
        }

        var path = Get("path", "file");
        if (path != null)
            return new PackageSpec { Kind = SpecKind.File, Raw = FilePrefix + path, Path = path };

        var git = Get("git", "url", "repository");
        if (git != null)
        {
            var reference = Get("tag", "branch", "commit", "rev", "ref", "version", "range");
            var located = Parse(git);
            if (located.Kind != SpecKind.Git)
                throw new PackageManagerException($"'{git}' is not the address of a git repository");

            return located with
            {
                Raw = reference != null ? $"{git}#{reference}" : git,
                Ref = CheckedRef(git, reference ?? located.Ref),
                Subdir = CheckedSubdir(git, Get("subdir", "directory", "path_in_repo") ?? located.Subdir),
            };
        }

        var alias = Get("name", "alias");
        if (alias != null)
        {
            var range = Get("version", "range");
            return new PackageSpec
            {
                Kind = SpecKind.Alias,
                Raw = alias + (range != null ? "@" + range : ""),
                AliasName = alias,
                AliasRange = range,
            };
        }

        throw new PackageManagerException("dependency table must contain 'git', 'path', or 'name'");
    }

    private static bool IsKnownHostShortcut(string scheme) =>
        scheme is "github" or "gh" or "gitlab" or "bitbucket" or "sr.ht" or "codeberg";

    private static string HostNameOf(string host) => host switch
    {
        "github" => "github.com",
        "gitlab" => "gitlab.com",
        "bitbucket" => "bitbucket.org",
        "sr.ht" => "git.sr.ht",
        "codeberg" => "codeberg.org",
        _ => host,
    };

    private static PackageSpec ParseHostShortcut(string raw, string scheme, string rest)
    {
        if (scheme == "gh") scheme = "github";

        string? @ref = null;
        var at = rest.LastIndexOf('@');
        if (at >= 0)
        {
            @ref = rest[(at + 1)..];
            rest = rest[..at];
        }

        var parts = rest.Split('/', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            throw new PackageManagerException($"invalid spec '{raw}': expected 'owner/repo'");

        var owner = parts[0];
        var repo = parts[1];
        string? subdir = parts.Length > 2 ? parts[2] : null;

        var cloneUrl = $"https://{HostNameOf(scheme)}/{owner}/{repo}{(scheme == "sr.ht" ? "" : ".git")}";

        return new PackageSpec
        {
            Kind = SpecKind.Git,
            Raw = raw,
            Host = scheme,
            Owner = owner,
            Repo = repo,
            CloneUrl = cloneUrl,
            Ref = CheckedRef(raw, @ref),
            Subdir = CheckedSubdir(raw, subdir),
        };
    }

    /// <summary>A ref ends up on the command line of git, where a leading dash would make it an option.</summary>
    private static string? CheckedRef(string raw, string? reference)
    {
        if (reference?.StartsWith('-') == true)
            throw new PackageManagerException($"invalid spec '{raw}': '{reference}' is not a tag, branch or commit");
        return reference;
    }

    private static string? CheckedSubdir(string raw, string? subdir)
    {
        if (NebraHome.NormalizeSubdir(subdir)?.Split('/').Any(segment => segment is "" or "." or "..") == true)
            throw new PackageManagerException($"invalid spec '{raw}': '{subdir}' is not a directory of the repository");
        return subdir;
    }

    private static readonly Regex UrlRegex = new(
        @"^(?:git\+)?(?<proto>https?|ssh|git)://(?:(?<userinfo>[^@/]+)@)?(?<host>[^:/]+(?::\d+)?)/(?<path>[^#]+?)(?:\.git)?/?(?:#(?<ref>.+))?$",
        RegexOptions.Compiled);

    /// <summary>The short form of an SSH address, <c>git@host:owner/repo.git</c>.</summary>
    private static readonly Regex ScpAddress = new(@"^[\w.-]+@(?<host>[\w.-]+):(?<path>[^#]+?)(?:\.git)?/?(?:#(?<ref>.+))?$", RegexOptions.Compiled);

    private static PackageSpec ParseUrl(string raw, string s)
    {
        var match = UrlRegex.Match(s);
        if (!match.Success) match = ScpAddress.Match(s);
        if (!match.Success)
            throw new PackageManagerException($"invalid git url '{raw}'");

        var segments = match.Groups["path"].Value.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            throw new PackageManagerException($"invalid git url '{raw}': expected the path of a repository");

        var address = s.Split('#')[0].TrimEnd('/');
        if (address.StartsWith("git+", StringComparison.OrdinalIgnoreCase)) address = address[4..];
        if (!address.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) address += ".git";

        return new PackageSpec
        {
            Kind = SpecKind.Git,
            Raw = raw,
            Host = match.Groups["host"].Value.ToLowerInvariant(),
            Owner = string.Join('/', segments[..^1]),
            Repo = segments[^1],
            CloneUrl = address,
            Ref = CheckedRef(raw, match.Groups["ref"].Success ? match.Groups["ref"].Value : null),
        };
    }

    private static PackageSpec ParseAlias(string raw, string s)
    {
        string name;
        string? range = null;
        var at = s.LastIndexOf('@');
        if (at > 0) // avoid @scope at position 0
        {
            name = s[..at];
            range = s[(at + 1)..];
        }
        else
        {
            name = s;
        }

        if (!PackageName.IsValid(name))
            throw new PackageManagerException($"'{raw}' is not a package: expected '@scope/name', 'github:owner/repo', a git URL or 'file:<path>'");

        return new PackageSpec
        {
            Kind = SpecKind.Alias,
            Raw = raw,
            AliasName = name,
            AliasRange = range,
        };
    }
}
