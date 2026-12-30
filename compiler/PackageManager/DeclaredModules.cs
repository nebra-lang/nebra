using System.Text.RegularExpressions;
using Nebra.Configuration;

namespace Nebra.PackageManager;

/// <summary>
/// Finds packages whose declarations are for a module of another name than the one the project
/// installs them under. An import of that name compiles, as the declaration is found, but there is
/// no Lua of that name when the program runs.
/// </summary>
internal static partial class DeclaredModules
{
    private const string EntryFile = "init.lua";
    private const string EntryDeclarations = "init.d.neb";

    /// <summary>One message for every such package among the dependencies of the project.</summary>
    public static IEnumerable<string> UnderOtherNames(Config config, IEnumerable<ResolvedPackage> packages)
    {
        return packages.Where(package => config.Dependencies.ContainsKey(package.Name) || config.DevDependencies.ContainsKey(package.Name))
            .Select(package => (package.Name, Module: OtherName(package)))
            .Where(package => package.Module != null)
            .Select(package => $"the types of '{package.Name}' are declared for the module '{package.Module}', which is not found when the program runs. "
                               + $"Import it as '{package.Name}', or name the dependency '{package.Module}' in nebra.toml.");
    }

    /// <summary>
    /// The module the package is meant to be, when it is not the installed name. Packages without
    /// Lua of their own describe modules of the host, and may name them as they like.
    /// </summary>
    private static string? OtherName(ResolvedPackage package)
    {
        if (!File.Exists(Path.Combine(package.Directory, EntryFile))) return null;

        var modules = Directory.GetFiles(package.Directory, "*.d.neb")
            .Order(StringComparer.Ordinal)
            .SelectMany(file => Declaration().Matches(File.ReadAllText(file)).Select(match => (Name: match.Groups[1].Value, IsEntry: Path.GetFileName(file) == EntryDeclarations)))
            .ToList();
        var isDeclared = modules.Exists(module => module.Name == package.Name || module.Name.StartsWith(package.Name + "/", StringComparison.Ordinal));
        return isDeclared ? null : modules.Find(module => module.IsEntry || module.Name == package.Manifest?.Name).Name;
    }

    [GeneratedRegex("""^\s*declare\s+module\s+["']([^"'\n]+)["']""", RegexOptions.Multiline)]
    private static partial Regex Declaration();
}
