using Nebra.Configuration;

namespace Nebra.PackageManager;

/// <summary>Reads the <c>nebra.toml</c> a package ships.</summary>
internal static class PackageManifest
{
    public const string FileName = "nebra.toml";

    /// <summary>The manifest of the package in <paramref name="directory"/>, or <c>null</c> when it has none.</summary>
    public static Config? Load(string directory)
    {
        var path = Path.Combine(directory, FileName);
        return File.Exists(path) ? Config.LoadFromFile(path) : null;
    }

    /// <summary>Whether <paramref name="manifest"/> has scripts that run while the package is installed.</summary>
    public static bool HasInstallScripts(Config? manifest)
    {
        return manifest != null && (manifest.Scripts.PreInstall.Count > 0 || manifest.Scripts.PostInstall.Count > 0);
    }
}
