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

    /// <summary>
    /// The arguments that name neither a source file nor a configuration. For <c>nebra run</c>,
    /// they are the ones of the program: everything from the first such argument on, or after a <c>--</c>.
    /// </summary>
    public IReadOnlyList<string> Others => _others;

    /// <summary>What is wrong with the files that are named, such as that they do not exist.</summary>
    public IReadOnlyList<string> Errors => _errors;

    /// <summary>
    /// Reads the <paramref name="arguments"/> of <paramref name="command"/>, whose paths are
    /// relative to <paramref name="directory"/>.
    /// </summary>
    public static SourceArguments Parse(string command, string[] arguments, string directory)
    {
        var parsed = new SourceArguments();
        var ownCount = command == "run" ? Array.FindIndex(arguments, argument => !NamesFile(argument)) : -1;
        if (ownCount < 0) ownCount = arguments.Length;

        foreach (var argument in arguments[..ownCount]) parsed.Read(argument, directory);
        parsed._others.AddRange(arguments[ownCount..].SkipWhile((argument, index) => index == 0 && argument == "--"));

        if (parsed.ConfigPath == null && parsed._files.Count > 0)
        {
            var project = ProjectDirectory.Find(SourcePaths.CommonDirectory(parsed._files));
            if (project != null) parsed.ConfigPath = Path.Combine(project, ProjectDirectory.ConfigFileName);
        }

        return parsed;
    }

    private static bool NamesFile(string argument)
    {
        return !argument.StartsWith('-') && (HasExtension(argument, ".toml") || HasExtension(argument, ".neb"));
    }

    private void Read(string argument, string directory)
    {
        var path = Path.GetFullPath(Path.Combine(directory, argument));
        if (!NamesFile(argument))
        {
            _others.Add(argument);
        }
        else if (HasExtension(argument, ".toml"))
        {
            if (ConfigPath != null) _errors.Add($"'{argument}' is a second configuration, only one can be used.");
            else if (File.Exists(path)) ConfigPath = path;
            else _errors.Add(MissingFile(argument, path));
        }
        else if (HasExtension(argument, ".d.neb"))
        {
            _errors.Add($"'{argument}' only declares types, there is nothing to compile in it. Files with declarations are listed in `globals` in nebra.toml.");
        }
        else if (!File.Exists(path))
        {
            _errors.Add(MissingFile(argument, path));
        }
        else if (!_files.Contains(path, SourcePaths.Comparer))
        {
            _files.Add(path);
        }
    }

    /// <summary>What to say about <paramref name="name"/> when there is no file at <paramref name="path"/>.</summary>
    public static string MissingFile(string name, string path) => Directory.Exists(path) ? $"'{name}' is a directory, not a file" : $"file not found: {name}";

    private static bool HasExtension(string argument, string extension)
    {
        return argument.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
    }
}
