using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nebra.Compiler;
using Nebra.Compiler.Codegen;
using Tomlyn;
using Tomlyn.Model;
using Tomlyn.Serialization;

namespace Nebra.Configuration;

/// <summary>
/// Reads a <c>nebra.toml</c> together with the files it extends. The files are merged as tables
/// before they become a <see cref="Config"/>, so a setting counts as set whenever it is written
/// down, also when it is written with its default value.
/// </summary>
internal sealed class ConfigLoader
{
    internal static readonly TomlSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PreferredObjectCreationHandling = JsonObjectCreationHandling.Replace,
        WriteIndented = true,
        IndentSize = 4,
        DefaultIgnoreCondition = TomlIgnoreCondition.WhenWritingNull
    };

    private const string ExtendsKey = "extends";

    private readonly string _root;
    private readonly bool _isPackage;
    private readonly HashSet<string> _merged = new(SourcePaths.Comparer);
    private readonly List<ConfigProblem> _warnings = [];

    private ConfigLoader(string path, bool isPackage)
    {
        _root = Path.GetDirectoryName(Path.GetFullPath(path))!;
        _isPackage = isPackage;
    }

    /// <summary>
    /// Loads the configuration of a project. Throws a <see cref="ConfigException"/> when a file
    /// cannot be read or a value makes no sense; what has no effect ends up in <paramref name="warnings"/>.
    /// </summary>
    public static Config LoadProject(string path, out IReadOnlyList<string> warnings)
    {
        var loader = new ConfigLoader(path, isPackage: false);
        var config = loader.LoadProject(path);
        warnings = loader._warnings.Select(loader.Describe).ToList();
        return config;
    }

    /// <summary>Loads the configuration of a project for an editor, which shows the mistakes at their places.</summary>
    public static LoadedConfig Read(string path)
    {
        var loader = new ConfigLoader(path, isPackage: false);
        try
        {
            return new LoadedConfig(loader.LoadProject(path), loader._warnings, loader._merged);
        }
        catch (ConfigException exception)
        {
            return new LoadedConfig(null, [.. loader._warnings, ConfigProblem.Of(exception.File, exception.Message, isError: true)], loader._merged);
        }
    }

    private Config LoadProject(string path)
    {
        var config = Load(path);
        if (config.Code.ImportPath == "package" && string.IsNullOrWhiteSpace(config.Name))
            throw new ConfigException(path, "import_path = \"package\" puts the name of the package in front of every module, so 'name' has to be set");

        CheckAutomaticImports(config);
        WarnAboutExtension(config);
        return config;
    }

    /// <summary>Reports two modules of <c>auto_imports</c> that get the same name, which may come from different files.</summary>
    private static void CheckAutomaticImports(Config config)
    {
        var clash = config.Code.AutoImports.Where(entry => !string.IsNullOrWhiteSpace(entry)).DistinctBy(AutomaticImports.ModuleOf)
            .GroupBy(AutomaticImports.NameOf).FirstOrDefault(modules => modules.Count() > 1);
        if (clash == null) return;

        var place = ConfigPlaces.Of(config, "code", "auto_imports");
        throw new ConfigException(place.File,
            $"({place.StartLn},{place.StartCol}): {string.Join(" and ", clash.Select(module => $"'{module}'"))} are both known as '{clash.Key}', and a file can only have one of them");
    }

    /// <summary>Warns about an <c>import_extension</c> that names files no loader looks for, by the settings of all files together.</summary>
    private void WarnAboutExtension(Config config)
    {
        var extension = config.Code.ImportExtension;
        if (extension.Length == 0) return;

        var place = ConfigPlaces.Of(config, "code", "import_extension");
        var position = $"({place.StartLn},{place.StartCol})";
        if (extension.All(char.IsLetterOrDigit))
            Warn(place.File, $"{position}: import_extension is added as it is, so the module 'main' is loaded as 'main{extension}'. Did you mean '.{extension}'?");
        else if (extension.StartsWith('.') && LuaLibraries.AreAskedFirst(config.Code.ImportStatement))
            Warn(place.File, $"{position}: with import_extension the module 'main' is loaded as 'main{extension}', which the 'require' of Lua does not find. It is for hosts with an import_statement of their own");
    }

    private string Describe(ConfigProblem problem)
    {
        return $"{Path.GetRelativePath(_root, problem.File)}({problem.Line},{problem.Column}): {problem.Message}";
    }

    /// <summary>
    /// Loads the manifest of an installed package. Its author has to answer for mistakes in it, so
    /// only a file that cannot be read is an error. What it extends may lie outside of the package
    /// and be missing.
    /// </summary>
    public static Config LoadPackage(string path)
    {
        return new ConfigLoader(path, isPackage: true).Load(path);
    }

    private Config Load(string path)
    {
        var table = ReadMerged(Path.GetFullPath(path), []);
        var config = _merged.Count == 1 ? Deserialize(path, File.ReadAllText(path)) : Deserialize(path, TomlSerializer.Serialize(table, Options));
        config.ProjectRoot = _root;
        config.Files = [.. _merged];
        config.Extends = table.TryGetValue(ExtendsKey, out var extends) ? Strings(extends) : [];
        if (string.Equals(config.Preset, "strict", StringComparison.OrdinalIgnoreCase)) config.Rules.ApplyStrictPreset();
        return config;
    }

    /// <summary>
    /// The settings of <paramref name="path"/> and, where it leaves them open, of the files it
    /// extends. <paramref name="chain"/> holds the files that led here.
    /// </summary>
    private TomlTable ReadMerged(string path, List<string> chain)
    {
        _merged.Add(path);
        var text = TextOf(path);
        var syntax = ConfigSyntax.Parse(path, text);
        var config = Deserialize(path, text);
        if (!_isPackage) Check(path, syntax, config);

        var own = TomlSerializer.Deserialize<TomlTable>(text)!;
        if (chain.Count > 0) ConfigPaths.Relocate(own, Path.GetDirectoryName(path)!, _root);

        List<string> current = [.. chain, path];
        var bases = new TomlTable();
        foreach (var extended in config.Extends)
        {
            var file = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, extended));
            if (current.Contains(file, SourcePaths.Comparer))
            {
                var circle = current.Append(file).SkipWhile(step => !SourcePaths.IsSame(step, file)).Select(step => Path.GetRelativePath(_root, step));
                throw new ConfigException(path, $"{syntax.PositionOf(ExtendsKey)}: files extend each other in a circle: {string.Join(" -> ", circle)}");
            }

            if (_merged.Contains(file)) continue;

            if (!File.Exists(file))
            {
                if (_isPackage) continue;

                _merged.Add(file);
                throw new ConfigException(path, $"{syntax.PositionOf(ExtendsKey)}: the file '{extended}' to extend does not exist");
            }

            ConfigMerge.AddMissing(bases, ReadMerged(file, current));
        }

        bases.Remove(ExtendsKey);
        ConfigMerge.AddMissing(own, bases);
        return own;
    }

    private static string TextOf(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ConfigException(path, exception.Message);
        }
    }

    private static Config Deserialize(string path, string text)
    {
        try
        {
            return TomlSerializer.Deserialize<Config>(text, Options) ?? new Config();
        }
        catch (TomlException exception)
        {
            throw new ConfigException(path, TypeMismatch.Describe(exception.Message.Replace(") : error : ", "): "), path, text));
        }
    }

    private static List<string> Strings(object value)
    {
        return value is TomlArray array ? array.OfType<string>().ToList() : [];
    }

    private void Check(string path, ConfigSyntax syntax, Config config)
    {
        RequireOneOf(path, syntax, config.Preset ?? "relaxed", ["relaxed", "strict"], "preset");
        RequireOneOf(path, syntax, config.Code.ImportPath, ["root", "package", "relative"], "code", "import_path");
        RequireOneOf(path, syntax, config.Code.IndexBase.ToString(CultureInfo.InvariantCulture), ["0", "1"], "code", "index_base");
        config.Code.ImportPath = config.Code.ImportPath.ToLowerInvariant();
        if (!config.Code.ImportStatement.Contains("%s", StringComparison.Ordinal))
        {
            throw new ConfigException(path, $"{syntax.PositionOf("code", "import_statement")}: import_statement needs a '%s' where the path of the module belongs, such as \"require(%s)\"");
        }

        if (LuaTemplates.ProblemOfImport(config.Code.ImportStatement) is { } importProblem)
        {
            throw new ConfigException(path, $"{syntax.PositionOf("code", "import_statement")}: import_statement is no Lua expression, such as \"require(%s)\": {importProblem}");
        }

        if (!string.IsNullOrWhiteSpace(config.RuntimeGlobal) && !RuntimeGlobal.IsPath(config.RuntimeGlobal))
        {
            throw new ConfigException(path,
                $"{syntax.PositionOf("runtime_global")}: '{config.RuntimeGlobal}' is no name Lua can read a global by. Expected a name such as \"MyLibrary\", or several joined by dots");
        }

        if (!string.IsNullOrWhiteSpace(config.RuntimeGlobal) && RuntimeGlobal.IsEnvironment(config.RuntimeGlobal))
        {
            throw new ConfigException(path, $"{syntax.PositionOf("runtime_global")}: '{config.RuntimeGlobal}' is the table of all globals and cannot be the one of a package. Expected a name such as \"MyLibrary\"");
        }

        if (!string.IsNullOrWhiteSpace(config.RuntimeGlobal) && LuaLibraries.Answers(config.RuntimeGlobal, config.Target))
            Warn(path, $"{syntax.PositionOf("runtime_global")}: the package replaces the library '{config.RuntimeGlobal}' of Lua, which other code needs");

        if (!string.IsNullOrWhiteSpace(config.RuntimeExport) && !config.RuntimeExport.Contains("%value", StringComparison.Ordinal))
        {
            throw new ConfigException(path, $"{syntax.PositionOf("runtime_export")}: runtime_export needs a '%value' where the exports belong, such as \"Package.Export(%name, %value)\"");
        }

        if (!string.IsNullOrWhiteSpace(config.RuntimeExport) && LuaTemplates.ProblemOfExport(config.RuntimeExport) is { } exportProblem)
        {
            throw new ConfigException(path, $"{syntax.PositionOf("runtime_export")}: runtime_export is no Lua statement, such as \"Package.Export(%name, %value)\": {exportProblem}");
        }

        if (LuaGenerator.ConcatOperator(config) == null)
        {
            throw new ConfigException(path,
                $"{syntax.PositionOf("code", "concat_operator")}: '{config.Code.ConcatOperator}' cannot join strings. Expected one of: + - * / // % ^ ..");
        }

        foreach (var (pattern, names) in config.Sides)
        {
            var position = syntax.PositionOf("sides", pattern);
            if (names.Find(name => SideExtensions.ParseSideName(name) == Side.None) is { } unknown)
                throw new ConfigException(path, $"{position}: unknown side '{unknown}' for \"{pattern}\". Expected: client, server, shared, all");
            if (names.Count == 0) Warn(path, $"{position}: \"{pattern}\" names no side, so its files are not restricted");
        }

        foreach (var problem in ConfigKeys.Unknown(syntax)) Warn(path, problem);
    }

    private static void RequireOneOf(string path, ConfigSyntax syntax, string value, string[] allowed, params string[] key)
    {
        if (allowed.Contains(value, StringComparer.OrdinalIgnoreCase)) return;
        throw new ConfigException(path, $"{syntax.PositionOf(key)}: invalid {key[^1]} '{value}'. Expected: {string.Join(", ", allowed)}");
    }

    private void Warn(string path, string problem)
    {
        _warnings.Add(ConfigProblem.Of(path, problem, isError: false));
    }
}
