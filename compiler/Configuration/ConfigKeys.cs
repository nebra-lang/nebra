using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nebra.PackageManager;
using Tomlyn.Serialization;

namespace Nebra.Configuration;

/// <summary>
/// The keys <c>nebra.toml</c> knows, taken from the properties of <see cref="Config"/> and its
/// sections, and the messages about the ones it does not. Without them a typing mistake would
/// leave a setting at its default and nobody would notice.
/// </summary>
internal static class ConfigKeys
{
    private static readonly Dictionary<string, HashSet<string>> Sections = SettingsOf(typeof(Config))
        .Where(property => property.PropertyType.Name.EndsWith("Section", StringComparison.Ordinal))
        .ToDictionary(KeyOf, property => SettingsOf(property.PropertyType).Select(KeyOf).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);

    private static readonly HashSet<string> TopLevel = SettingsOf(typeof(Config)).Select(KeyOf).ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<PropertyInfo> SettingsOf(Type type)
    {
        return type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.SetMethod != null
            && property.GetCustomAttribute<TomlIgnoreAttribute>() == null && property.GetCustomAttribute<JsonIgnoreAttribute>() == null);
    }

    private static string KeyOf(PropertyInfo property) => JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name);

    /// <summary>
    /// The first setting <paramref name="syntax"/> writes as a section although it holds a single value or a list, as in
    /// <c>[target]</c>, or a section written as an entry of a list, as in <c>[[rules]]</c>. <c>IsEntry</c> tells of one that
    /// holds a list and is written as an entry of it, as in <c>[[globals]]</c>.
    /// </summary>
    public static (string Setting, string Position, bool IsEntry)? WrittenAsSection(ConfigSyntax syntax)
    {
        foreach (var key in syntax.Keys)
        {
            var name = key.Path[0];
            var isSection = Sections.ContainsKey(name);
            if (key.IsEntry && isSection && key.Path.Count == 1) return (name, key.Position, false);

            var path = key.Path.Take(isSection ? 2 : 1).ToList();
            var hasParts = key.Path.Count > path.Count || key.IsSection && (!isSection || path.Count == 2);
            if (hasParts && SettingAt(path) is { } setting && !typeof(IDictionary).IsAssignableFrom(setting.PropertyType))
                return (string.Join('.', path), key.Position, key.IsEntry && typeof(IList).IsAssignableFrom(setting.PropertyType));
        }

        return null;
    }

    private static PropertyInfo? SettingAt(List<string> path)
    {
        var setting = SettingsOf(typeof(Config)).FirstOrDefault(property => KeyOf(property) == path[0]);
        return path.Count == 1 || setting == null ? setting : SettingsOf(setting.PropertyType).FirstOrDefault(property => KeyOf(property) == path[1]);
    }

    /// <summary>One message for every key of <paramref name="syntax"/> that has no effect.</summary>
    public static IEnumerable<string> Unknown(ConfigSyntax syntax)
    {
        var unknownSections = new List<IReadOnlyList<string>>();
        foreach (var key in syntax.Keys)
        {
            if (unknownSections.Exists(section => key.Path.Take(section.Count).SequenceEqual(section))) continue;
            if (ProblemWith(key) is not { } problem) continue;

            unknownSections.Add(key.Path);
            yield return $"{key.Position}: {problem}";
        }
    }

    private static string? ProblemWith(ConfigKey key)
    {
        var name = key.Path[0];
        if (!TopLevel.Contains(name)) return $"unknown {(key.IsSection ? "section" : "key")} '{name}' is ignored{HintFor(name, TopLevel, section: null)}";
        if (key.Path.Count == 1) return null;

        if (Sections.TryGetValue(name, out var settings))
        {
            return settings.Contains(key.Path[1]) ? null : $"unknown key '{key.Path[1]}' in [{name}] is ignored{HintFor(key.Path[1], settings, name)}";
        }

        var isDependencyField = name.EndsWith("dependencies", StringComparison.Ordinal) && key.Path.Count == 3;
        return isDependencyField && !PackageSpec.TableFields.Contains(key.Path[2])
            ? $"unknown key '{key.Path[2]}' of the dependency '{key.Path[1]}' is ignored{HintFor(key.Path[2], PackageSpec.TableFields, name)}"
            : null;
    }

    private static string HintFor(string written, IReadOnlyCollection<string> known, string? section)
    {
        if (section != null && TopLevel.Contains(written) && !Sections.ContainsKey(written)) return $". '{written}' belongs above the first section";
        if (Sections.FirstOrDefault(other => other.Key != section && other.Value.Contains(written)).Key is { } home) return $". '{written}' belongs in [{home}]";

        var closest = known.MinBy(candidate => DistanceBetween(written, candidate));
        return closest != null && DistanceBetween(written, closest) <= Math.Max(1, written.Length / 3) ? $". Did you mean '{closest}'?" : "";
    }

    /// <summary>How many letters have to be added, removed or replaced to turn one word into the other.</summary>
    private static int DistanceBetween(string left, string right)
    {
        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        for (var row = 1; row <= left.Length; row++)
        {
            var current = new int[right.Length + 1];
            current[0] = row;
            for (var column = 1; column <= right.Length; column++)
            {
                var replaced = previous[column - 1] + (left[row - 1] == right[column - 1] ? 0 : 1);
                current[column] = Math.Min(replaced, Math.Min(previous[column], current[column - 1]) + 1);
            }

            previous = current;
        }

        return previous[^1];
    }
}
