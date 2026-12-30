using Nebra.Compiler;

namespace Nebra;

/// <summary>
/// What <c>nebra build</c> and <c>nebra run</c> are given to compile: source files, and the
/// configuration to compile them with.
/// </summary>
internal sealed class SourceArguments
{
    private readonly List<string> _files = [];
    private readonly List<string> _others = [];
    private readonly List<string> _errors = [];

    /// <summary>The full paths of the source files; empty when the whole project is meant.</summary>
    public IReadOnlyList<string> Files => _files;

    /// <summary>
    /// The full path of the configuration: the file named on the command line, or the
    /// <c>nebra.toml</c> nearest to the source files. <c>null</c> when there is neither.
    /// </summary>
    public string? ConfigPath { get; private set; }

    /// <summary>The arguments before a <c>--</c> that name neither a source file nor a configuration.</summary>
    public IReadOnlyList<string> Others => _others;

    /// <summary>The arguments after a <c>--</c>, which are for the program.</summary>
    public IReadOnlyList<string> AfterSeparator { get; private set; } = [];

    /// <summary>What is wrong with the files that are named, such as that they do not exist.</summary>
    public IReadOnlyList<string> Errors => _errors;

    /// <summary>Reads <paramref name="arguments"/>, whose paths are relative to <paramref name="directory"/>.</summary>
    public static SourceArguments Parse(string[] arguments, string directory)
    {
        var parsed = new SourceArguments();
        var separator = Array.IndexOf(arguments, "--");
        if (separator >= 0) parsed.AfterSeparator = arguments[(separator + 1)..];

        foreach (var argument in separator < 0 ? arguments : arguments[..separator])
        {
            parsed.Read(argument, directory);
        }

        if (parsed.ConfigPath == null && parsed._files.Count > 0)
        {
            var project = ProjectDirectory.Find(SourcePaths.CommonDirectory(parsed._files));
            if (project != null) parsed.ConfigPath = Path.Combine(project, ProjectDirectory.ConfigFileName);
        }

        return parsed;
    }

    private void Read(string argument, string directory)
    {
        var path = Path.GetFullPath(Path.Combine(directory, argument));
        if (argument.StartsWith('-'))
        {
            _others.Add(argument);
        }
        else if (HasExtension(argument, ".toml"))
        {
            if (ConfigPath != null) _errors.Add($"'{argument}' is a second configuration, only one can be used.");
            else if (File.Exists(path)) ConfigPath = path;
            else _errors.Add($"file not found: {argument}");
        }
        else if (HasExtension(argument, ".d.neb"))
        {
            _errors.Add($"'{argument}' only declares types, there is nothing to compile in it. Files with declarations are listed in `globals` in nebra.toml.");
        }
        else if (HasExtension(argument, ".neb"))
        {
            if (!File.Exists(path)) _errors.Add($"file not found: {argument}");
            else if (!_files.Contains(path)) _files.Add(path);
        }
        else
        {
            _others.Add(argument);
        }
    }

    private static bool HasExtension(string argument, string extension)
    {
        return argument.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
    }
}
