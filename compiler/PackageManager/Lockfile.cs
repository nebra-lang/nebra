using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Nebra.Configuration;
using Tomlyn;

namespace Nebra.PackageManager;

/// <summary>
/// Resolved state of the dependency graph, persisted as <c>nebra.lock</c>. Entries are
/// sorted by name so the file is reproducible.
/// </summary>
public sealed class Lockfile
{
    public const string FileName = "nebra.lock";

    private const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    public List<LockedPackage> Packages { get; set; } = [];

    private static readonly TomlSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        IndentSize = 4,
        DefaultIgnoreCondition = TomlIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// Reads the lockfile at <paramref name="path"/>, <c>null</c> when there is none. One that
    /// cannot be read is an error: going on without it would lose the pinned commits.
    /// </summary>
    public static Lockfile? Load(string path)
    {
        if (!File.Exists(path)) return null;

        Lockfile? lockfile;
        try
        {
            lockfile = TomlSerializer.Deserialize<Lockfile>(File.ReadAllText(path), Options);
        }
        catch (Exception exception) when (exception is TomlException or IOException or UnauthorizedAccessException)
        {
            throw Unreadable(exception.Message);
        }

        if (lockfile == null) throw Unreadable("it is empty");
        if (lockfile.Version != CurrentVersion) throw Unreadable($"it has version {lockfile.Version}, this version of Nebra knows {CurrentVersion}");

        var broken = lockfile.Packages.FirstOrDefault(package => !package.IsComplete);
        if (broken != null) throw Unreadable($"the entry of '{broken.Name}' is not complete");

        var repeated = lockfile.Packages.GroupBy(package => package.Name, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1);
        if (repeated != null) throw Unreadable($"it has several entries for '{repeated.Key}'");
        return lockfile;
    }

    private static PackageManagerException Unreadable(string reason)
    {
        return new PackageManagerException(
            $"{FileName} cannot be read: {reason.TrimEnd('.')}. Restore it, or run `nebra pm update` to resolve every dependency anew.");
    }

    /// <summary>Writes the lockfile, unless <paramref name="path"/> holds the same already.</summary>
    public void Save(string path)
    {
        var text = Render();
        if (File.Exists(path) && File.ReadAllText(path) == text) return;

        File.WriteAllText(path, text);
    }

    /// <summary>
    /// The text of the lockfile, with a <c>[[packages]]</c> table per package and a line per field,
    /// which version control can compare. The serializer would put all packages on one line.
    /// </summary>
    private string Render()
    {
        var sb = new StringBuilder();
        sb.Append("version = ").Append(Version).Append('\n');

        foreach (var package in Packages.OrderBy(package => package.Name, StringComparer.Ordinal))
        {
            sb.Append("\n[[packages]]\n");
            Append(sb, "name", package.Name);
            Append(sb, "spec", package.Spec);
            Append(sb, "source", package.Source);
            Append(sb, "resolved", package.Resolved);
            Append(sb, "commit", package.Commit);
            Append(sb, "version", package.Version);
            Append(sb, "integrity", package.Integrity);
            Append(sb, "subdir", package.Subdir);
            if (package.Deps.Count == 0)
            {
                sb.Append("deps = []\n");
                continue;
            }

            sb.Append("deps = [\n");
            foreach (var dependency in package.Deps.Order(StringComparer.Ordinal))
                sb.Append("    ").Append(TomlText.Quote(dependency)).Append(",\n");
            sb.Append("]\n");
        }

        return sb.ToString();
    }

    private static void Append(StringBuilder text, string key, string? value)
    {
        if (value != null) text.Append(key).Append(" = ").Append(TomlText.Quote(value)).Append('\n');
    }

    public LockedPackage? Find(string name) =>
        Packages.FirstOrDefault(p => p.Name == name);

    /// <summary>The names of <paramref name="roots"/> and of everything the lockfile says they depend on.</summary>
    public HashSet<string> Reachable(IEnumerable<string> roots)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(roots);
        while (pending.TryPop(out var name))
        {
            if (!reached.Add(name)) continue;
            foreach (var dependency in Find(name)?.Deps ?? []) pending.Push(dependency);
        }

        return reached;
    }
}

/// <summary>
/// One entry in the lockfile. All fields are populated at resolve time.
/// </summary>
public sealed partial class LockedPackage
{
    public string Name { get; set; } = "";

    /// <summary>Original spec as written in the manifest.</summary>
    public string Spec { get; set; } = "";

    /// <summary>The git spec the registry had for the package, when <see cref="Spec"/> is a registry name.</summary>
    public string? Source { get; set; }

    /// <summary>Canonical source identifier, e.g. <c>github:foo/repo</c>, or <c>file:</c> with the path from the project.</summary>
    public string Resolved { get; set; } = "";

    /// <summary>Full commit SHA; empty for a local directory.</summary>
    public string Commit { get; set; } = "";

    /// <summary>Semver string if the ref was a semver tag.</summary>
    public string? Version { get; set; }

    /// <summary>
    /// Content hash of the package contents, <c>sha256-&lt;hex&gt;</c>. Empty for a local directory,
    /// whose contents change without being installed again.
    /// </summary>
    public string Integrity { get; set; } = "";

    /// <summary>Optional subdir within the repo that is the package root.</summary>
    public string? Subdir { get; set; }

    /// <summary>Dependency names - resolved packages are looked up by name in the same lockfile.</summary>
    public List<string> Deps { get; set; } = [];

    internal bool IsLocal => Resolved.StartsWith(PackageSpec.FilePrefix, StringComparison.Ordinal);

    /// <summary>
    /// Whether the entry can be used. The name and the commit become parts of paths and arguments
    /// of git, so anything but a name and a hash is refused.
    /// </summary>
    internal bool IsComplete => PackageName.IsValid(Name) && Spec.Length > 0 && (IsLocal || CommitHash().IsMatch(Commit));

    [GeneratedRegex("^([0-9a-f]{40}|[0-9a-f]{64})$")]
    private static partial Regex CommitHash();
}
