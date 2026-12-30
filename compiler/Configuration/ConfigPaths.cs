using Tomlyn.Model;

namespace Nebra.Configuration;

/// <summary>
/// Makes the relative paths of an extended file work for the project that extends it. A path that
/// exists in the project stays as it is. One that only exists next to the extended file is
/// rewritten to lead there, so a shared file can bring its own declarations and annotations.
/// </summary>
internal static class ConfigPaths
{
    private const string LocalDependency = "file:";

    /// <summary>Rewrites the paths of <paramref name="settings"/>, read in <paramref name="directory"/>, for the project at <paramref name="root"/>.</summary>
    public static void Relocate(TomlTable settings, string directory, string root)
    {
        foreach (var key in new[] { "globals", "annotations" }) RelocateList(settings, key, directory, root);
        if (settings.TryGetValue("code", out var code) && code is TomlTable section) RelocateList(section, "libs", directory, root);

        if (settings.TryGetValue("assets", out var assets) && assets is TomlTable files)
        {
            var relocated = files.Select(file => KeyValuePair.Create(Relocated(file.Key, directory, root), file.Value)).ToList();
            files.Clear();
            foreach (var (source, target) in relocated) files[source] = target;
        }

        foreach (var key in new[] { "dependencies", "dev_dependencies", "peer_dependencies" })
        {
            if (settings.TryGetValue(key, out var table) && table is TomlTable dependencies) RelocateDependencies(dependencies, directory, root);
        }
    }

    private static void RelocateList(TomlTable settings, string key, string directory, string root)
    {
        if (!settings.TryGetValue(key, out var value) || value is not TomlArray paths) return;

        for (var index = 0; index < paths.Count; index++)
        {
            if (paths[index] is string path) paths[index] = Relocated(path, directory, root);
        }
    }

    private static void RelocateDependencies(TomlTable dependencies, string directory, string root)
    {
        foreach (var (name, value) in dependencies.ToList())
        {
            if (value is string specifier && specifier.StartsWith(LocalDependency, StringComparison.OrdinalIgnoreCase))
                dependencies[name] = LocalDependency + Relocated(specifier[LocalDependency.Length..], directory, root);
            else if (value is TomlTable table && table.TryGetValue("path", out var path) && path is string text)
                table["path"] = Relocated(text, directory, root);
        }
    }

    private static string Relocated(string path, string directory, string root)
    {
        var besideFile = Path.Combine(directory, path);
        return Path.IsPathRooted(path) || Path.Exists(Path.Combine(root, path)) || !Path.Exists(besideFile)
            ? path
            : Path.GetRelativePath(root, besideFile).Replace('\\', '/');
    }
}
