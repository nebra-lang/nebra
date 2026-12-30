using System.Globalization;
using System.Text.RegularExpressions;

namespace Nebra.PackageManager;

/// <summary>
/// Minimal semver (major.minor.patch[-pre]). Tolerates leading 'v'.
/// </summary>
public sealed class SemVer : IComparable<SemVer>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string? PreRelease { get; }
    public string Raw { get; }

    internal SemVer(int major, int minor, int patch, string? pre = null, string? raw = null)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        PreRelease = pre;
        Raw = raw ?? $"{major}.{minor}.{patch}" + (pre == null ? "" : "-" + pre);
    }

    /// <summary>Parses a complete version; one that leaves out the minor or patch number is none.</summary>
    public static bool TryParse(string input, out SemVer? version)
    {
        version = PartialVersion.TryParse(input) is { Minor: { } minor, Patch: { } patch } parsed
            ? new SemVer(parsed.Major, minor, patch, parsed.PreRelease, input.Trim())
            : null;
        return version != null;
    }

    public int CompareTo(SemVer? other)
    {
        if (other is null) return 1;
        var numbers = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        if (numbers != 0) return numbers;
        if (PreRelease is null || other.PreRelease is null) return (PreRelease is null).CompareTo(other.PreRelease is null);
        return ComparePreReleases(PreRelease.Split('.'), other.PreRelease.Split('.'));
    }

    /// <summary>Whether both versions have the same numbers, pre-release aside.</summary>
    internal bool HasNumbersOf(SemVer other)
    {
        return (Major, Minor, Patch) == (other.Major, other.Minor, other.Patch);
    }

    /// <summary>Compares identifier by identifier: numbers by value and before words, the shorter list first.</summary>
    private static int ComparePreReleases(string[] left, string[] right)
    {
        for (var index = 0; index < Math.Min(left.Length, right.Length); index++)
        {
            var leftIsNumber = int.TryParse(left[index], NumberStyles.None, CultureInfo.InvariantCulture, out var leftNumber);
            var rightIsNumber = int.TryParse(right[index], NumberStyles.None, CultureInfo.InvariantCulture, out var rightNumber);

            var comparison = leftIsNumber && rightIsNumber ? leftNumber.CompareTo(rightNumber)
                : leftIsNumber != rightIsNumber ? rightIsNumber.CompareTo(leftIsNumber)
                : string.CompareOrdinal(left[index], right[index]);
            if (comparison != 0) return comparison;
        }

        return left.Length.CompareTo(right.Length);
    }

    public override string ToString() => Raw;
}

/// <summary>
/// A version as ranges write it, where the minor and patch numbers may be left out or be a
/// wildcard: <c>1</c>, <c>1.2</c>, <c>1.x</c>, <c>v1.2.3-beta.1</c>.
/// </summary>
internal sealed record PartialVersion(int Major, int? Minor, int? Patch, string? PreRelease, bool HasWildcard)
{
    private static readonly Regex Pattern = new(
        @"^[vV]?(?<major>\d+)(\.(?<minor>\d+|[xX*])(\.(?<patch>\d+|[xX*])(-(?<pre>[0-9A-Za-z.-]+))?(\+[0-9A-Za-z.-]+)?)?)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static PartialVersion? TryParse(string input)
    {
        var match = Pattern.Match(input.Trim());
        if (!match.Success) return null;
        if (!TryNumber(match.Groups["major"], out var major) || !TryNumber(match.Groups["minor"], out var minor) || !TryNumber(match.Groups["patch"], out var patch)) return null;

        var preRelease = match.Groups["pre"].Success ? match.Groups["pre"].Value : null;
        var hasWildcard = (match.Groups["minor"].Success && minor == null) || (match.Groups["patch"].Success && patch == null);
        return new PartialVersion(major!.Value, minor, minor == null ? null : patch, preRelease, hasWildcard);
    }

    /// <summary>The lowest version it stands for.</summary>
    public SemVer Lowest => new(Major, Minor ?? 0, Patch ?? 0, PreRelease);

    /// <summary>The first version above all it stands for, <c>null</c> for a complete one.</summary>
    public SemVer? Above => Minor == null ? new SemVer(Major + 1, 0, 0) : Patch == null ? new SemVer(Major, Minor.Value + 1, 0) : null;

    private static bool TryNumber(Group group, out int? number)
    {
        number = null;
        if (!group.Success || group.Value is "x" or "X" or "*") return true;
        if (!int.TryParse(group.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)) return false;

        number = parsed;
        return true;
    }
}

/// <summary>
/// Range-matching for semver tags: <c>1.2.3</c>, <c>^1.2</c>, <c>~1.2.3</c>, <c>&gt;=1.0.0</c>,
/// <c>1.x</c>, <c>*</c>, <c>latest</c>. Several separated by spaces or commas, such as
/// <c>&gt;=1.2 &lt;2</c>, have to hold together.
/// </summary>
public sealed class SemVerRange
{
    private static readonly Regex SpaceAfterOperator = new(@"([<>=^~])\s+", RegexOptions.Compiled);
    private static readonly string[] Operators = ["^", "~", ">=", "<=", ">", "<", "="];

    private readonly List<Bound> _bounds;

    private SemVerRange(string raw, List<Bound> bounds, bool isLiteral)
    {
        Raw = raw;
        _bounds = bounds;
        IsLiteral = isLiteral;
    }

    private sealed record Bound(SemVer Version, bool IsLower, bool IsInclusive)
    {
        public bool Allows(SemVer version)
        {
            var comparison = version.CompareTo(Version);
            return comparison == 0 ? IsInclusive : comparison > 0 == IsLower;
        }
    }

    public string Raw { get; }

    /// <summary>
    /// Whether the range is written as a plain version, such as <c>1.2.3</c> or <c>v1</c>, which
    /// may just as well be the name of a tag or branch.
    /// </summary>
    public bool IsLiteral { get; }

    public static bool TryParse(string input, out SemVerRange? range)
    {
        range = null;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var terms = SpaceAfterOperator.Replace(input.Trim(), "$1").Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var bounds = new List<Bound>();
        foreach (var term in terms)
        {
            if (term == "*" || term.Equals("latest", StringComparison.OrdinalIgnoreCase)) continue;

            var sign = Operators.FirstOrDefault(candidate => term.StartsWith(candidate, StringComparison.Ordinal)) ?? "";
            if (PartialVersion.TryParse(term[sign.Length..]) is not { } version) return false;
            bounds.AddRange(BoundsOf(sign, version));
        }

        var isLiteral = terms.Length == 1 && PartialVersion.TryParse(terms[0]) is { HasWildcard: false };
        range = new SemVerRange(input, bounds, isLiteral);
        return true;
    }

    private static IEnumerable<Bound> BoundsOf(string sign, PartialVersion version)
    {
        var lowest = version.Lowest;
        var above = version.Above;
        return sign switch
        {
            "^" => [From(lowest), Below(AboveCompatible(version))],
            "~" => [From(lowest), Below(above ?? new SemVer(lowest.Major, lowest.Minor + 1, 0))],
            ">=" => [From(lowest)],
            ">" => [above != null ? From(above) : new Bound(lowest, IsLower: true, IsInclusive: false)],
            "<" => [Below(lowest)],
            "<=" => [above != null ? Below(above) : new Bound(lowest, IsLower: false, IsInclusive: true)],
            _ => [From(lowest), above != null ? Below(above) : new Bound(lowest, IsLower: false, IsInclusive: true)],
        };
    }

    private static Bound From(SemVer version) => new(version, IsLower: true, IsInclusive: true);

    private static Bound Below(SemVer version) => new(version, IsLower: false, IsInclusive: false);

    /// <summary>The first version that may break what <paramref name="version"/> offers: a change of its first number that is not zero.</summary>
    private static SemVer AboveCompatible(PartialVersion version)
    {
        if (version.Major > 0 || version.Minor == null) return new SemVer(version.Major + 1, 0, 0);
        if (version.Minor > 0 || version.Patch == null) return new SemVer(0, version.Minor.Value + 1, 0);
        return new SemVer(0, 0, version.Patch.Value + 1);
    }

    /// <summary>
    /// Whether <paramref name="version"/> lies in the range. A pre-release does only when the range
    /// names a pre-release of the same version.
    /// </summary>
    public bool Satisfies(SemVer version)
    {
        if (version.PreRelease != null && !_bounds.Any(bound => bound.Version.PreRelease != null && bound.Version.HasNumbersOf(version))) return false;
        return _bounds.All(bound => bound.Allows(version));
    }

    /// <summary>
    /// Picks the highest version from the candidate list that satisfies this range.
    /// Returns null when nothing matches.
    /// </summary>
    public SemVer? PickBest(IEnumerable<SemVer> candidates)
    {
        return candidates.Where(Satisfies).Max();
    }

    public override string ToString() => Raw;
}
