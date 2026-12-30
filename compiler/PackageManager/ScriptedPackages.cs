namespace Nebra.PackageManager;

/// <summary>
/// The packages of a <c>nebra_modules/</c> directory whose install scripts ran. Each of them is a
/// copy that belongs to the project, so what its scripts change reaches no other one. For every
/// copy a file in the directory holds the integrity of the package it was made from and the one it
/// had after its scripts.
/// </summary>
internal sealed class ScriptedPackages
{
    public const string FileName = ".scripts";

    private readonly Dictionary<string, (string Fetched, string Changed)> _before;
    private readonly SortedDictionary<string, (string Fetched, string Changed)> _now = new(StringComparer.Ordinal);

    private ScriptedPackages(Dictionary<string, (string Fetched, string Changed)> before) => _before = before;

    public bool IsEmpty => _now.Count == 0;

    /// <summary>Reads the file at <paramref name="path"/>. A line that cannot be read counts as a package whose scripts did not run.</summary>
    public static ScriptedPackages Load(string path)
    {
        var packages = new Dictionary<string, (string Fetched, string Changed)>(StringComparer.Ordinal);
        foreach (var line in File.Exists(path) ? File.ReadAllLines(path) : [])
        {
            if (line.Split('\t') is [var name, var fetched, var changed]) packages[name] = (fetched, changed);
        }

        return new ScriptedPackages(packages);
    }

    public void Save(string path) => File.WriteAllLines(path, _now.Select(package => $"{package.Key}\t{package.Value.Fetched}\t{package.Value.Changed}"));

    /// <summary>Notes that the scripts of the package <paramref name="name"/> ran in its copy at <paramref name="directory"/>.</summary>
    public void Add(string name, string fetched, string directory) => _now[name] = (fetched, GitFetcher.ComputeIntegrity(directory));

    /// <summary>
    /// Whether <paramref name="directory"/> holds what the scripts of the package made of the files
    /// with the integrity <paramref name="fetched"/> in an earlier installation. It stays then.
    /// </summary>
    /// <exception cref="PackageManagerException">Somebody changed the files after the scripts ran.</exception>
    public bool Keep(string name, string fetched, string directory)
    {
        if (!_before.TryGetValue(name, out var before) || before.Fetched != fetched) return false;
        if (!Directory.Exists(directory) || ModulesDirectory.IsLink(directory)) return false;

        if (GitFetcher.ComputeIntegrity(directory) != before.Changed)
        {
            throw new PackageManagerException(
                $"integrity mismatch: the files in '{directory}' were changed after the scripts of '{name}' ran. Delete the directory, or install with --allow-scripts={name} to run them again.");
        }

        _now[name] = before;
        return true;
    }
}
