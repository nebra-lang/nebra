namespace Nebra.PackageManager;

/// <summary>
/// Which names a package can be installed under: <c>name</c> or <c>@scope/name</c>. The name is
/// the path of the package below <c>nebra_modules/</c>, and it comes from manifests and lockfiles
/// of other people, so nothing in it may lead anywhere else.
/// </summary>
public static class PackageName
{
    private const string ReservedCharacters = "/\\:*?\"<>|";

    /// <summary>Whether <paramref name="name"/> is <c>name</c> or <c>@scope/name</c> and stays inside of <c>nebra_modules/</c>.</summary>
    public static bool IsValid(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (name[0] != '@') return IsSegment(name);

        var slash = name.IndexOf('/');
        return slash > 0 && IsSegment(name[1..slash]) && IsSegment(name[(slash + 1)..]);
    }

    /// <summary>Throws when <paramref name="name"/> cannot be the name of an installed package.</summary>
    public static void Require(string? name)
    {
        if (IsValid(name)) return;

        throw new PackageManagerException(
            $"'{name}' is not a valid package name: expected 'name' or '@scope/name' without path separators or a leading dot");
    }

    private static bool IsSegment(string segment)
    {
        if (segment.Length == 0 || segment[0] is '.' or '@' or ' ' || segment[^1] is '.' or ' ') return false;
        return !segment.Any(character => char.IsControl(character) || ReservedCharacters.Contains(character));
    }
}
