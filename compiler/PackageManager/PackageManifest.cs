using Nebra.Configuration;

namespace Nebra.PackageManager;

/// <summary>Reads the <c>nebra.toml</c> a package ships.</summary>
internal static class PackageManifest
{
    public const string FileName = "nebra.toml";

    /// <summary>
    /// The manifest of the package in <paramref name="directory"/>, or <c>null</c> when it has
    /// none. Throws when it cannot be read.
    /// </summary>
    public static Config? Load(string directory)
    {
        var path = Path.Combine(directory, FileName);
        if (!File.Exists(path)) return null;

        try
        {
            return ConfigLoader.LoadPackage(path);
        }
        catch (ConfigException exception)
        {
            throw new PackageManagerException($"its {FileName} cannot be read: {exception.Message}");
        }
    }

    /// <summary>The manifest like <see cref="Load"/> returns it, and <c>null</c> as well when it cannot be read.</summary>
    public static Config? TryLoad(string directory)
    {
        try
        {
            return Load(directory);
        }
        catch (PackageManagerException exception)
        {
            Console.Error.WriteLine($"warning: '{directory}': {exception.Message}");
            return null;
        }
    }

    /// <summary>Whether <paramref name="manifest"/> has scripts that run while the package is installed.</summary>
    public static bool HasInstallScripts(Config? manifest)
    {
        return manifest != null && (manifest.Scripts.PreInstall.Count > 0 || manifest.Scripts.PostInstall.Count > 0);
    }
}
