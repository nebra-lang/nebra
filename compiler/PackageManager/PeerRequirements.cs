using Nebra.Configuration;

namespace Nebra.PackageManager;

/// <summary>
/// Checks <c>[peer_dependencies]</c>. They are not installed on their own, so whoever installs a
/// package that has some is told which are missing or have a version it does not work with.
/// </summary>
internal static class PeerRequirements
{
    /// <summary>One warning for every peer of the project and its packages that <paramref name="packages"/> do not fulfil.</summary>
    public static IEnumerable<string> Unfulfilled(Config project, IReadOnlyCollection<ResolvedPackage> packages)
    {
        var installed = packages.ToDictionary(package => package.Name, StringComparer.Ordinal);
        var requirements = project.PeerDependencies.Select(peer => (By: "this project", Peer: peer))
            .Concat(packages.SelectMany(package => (package.Manifest?.PeerDependencies ?? []).Select(peer => (By: $"'{package.Name}'", Peer: peer))));

        foreach (var (requiredBy, (name, value)) in requirements)
        {
            var wanted = value.ToString() ?? "";
            if (!installed.TryGetValue(name, out var package))
            {
                yield return $"{requiredBy} needs '{name}' ({wanted}), which is not installed. Add it to the dependencies in nebra.toml.";
            }
            else if (RangeOf(value) is { } range && VersionOf(package) is { } version && !range.Satisfies(version))
            {
                yield return $"{requiredBy} needs '{name}' ({wanted}), but {version} is installed.";
            }
        }
    }

    /// <summary>The versions a peer accepts: a range on its own, or the one at the end of a specifier.</summary>
    private static SemVerRange? RangeOf(object value)
    {
        if (value is string text && SemVerRange.TryParse(text, out var written)) return written;

        try
        {
            var spec = PackageSpec.FromValue(value);
            return SemVerRange.TryParse(spec.Ref ?? spec.AliasRange ?? "", out var range) ? range : null;
        }
        catch (PackageManagerException)
        {
            return null;
        }
    }

    private static SemVer? VersionOf(ResolvedPackage package)
    {
        return SemVer.TryParse(package.Entry.Version ?? package.Manifest?.Version ?? "", out var version) ? version : null;
    }
}
