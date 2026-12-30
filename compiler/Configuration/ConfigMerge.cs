using Tomlyn.Model;

namespace Nebra.Configuration;

/// <summary>Combines the tables of configuration files that extend each other.</summary>
internal static class ConfigMerge
{
    private const string ScriptsKey = "scripts";

    /// <summary>
    /// Adds to <paramref name="settings"/> what only <paramref name="extended"/> has. Sections are
    /// merged setting by setting, tables such as <c>[sides]</c> entry by entry, and lists of both
    /// are joined, those of the extended file first.
    /// </summary>
    public static void AddMissing(TomlTable settings, TomlTable extended)
    {
        foreach (var (key, value) in extended)
        {
            if (!settings.TryGetValue(key, out var own)) settings[key] = value;
            else if (own is TomlArray ownList && value is TomlArray list) settings[key] = Joined(list, ownList, isDistinct: true);
            else if (own is TomlTable ownSection && value is TomlTable section) AddMissingEntries(ownSection, section, key);
        }
    }

    private static void AddMissingEntries(TomlTable settings, TomlTable extended, string section)
    {
        foreach (var (key, value) in extended)
        {
            if (!settings.TryGetValue(key, out var own)) settings[key] = value;
            else if (section != "sides" && own is TomlArray ownList && value is TomlArray list) settings[key] = Joined(list, ownList, section != ScriptsKey);
        }
    }

    /// <summary>One list out of two. Scripts may repeat a command, everything else is needed once.</summary>
    private static TomlArray Joined(TomlArray first, TomlArray second, bool isDistinct)
    {
        var joined = new TomlArray();
        foreach (var item in first.Concat(second))
        {
            if (!isDistinct || !joined.Contains(item)) joined.Add(item!);
        }

        return joined;
    }
}
