using System.Text.Json.Serialization;
using Tomlyn;
using Nebra.Syntax;

namespace Nebra.Configuration;

/// <summary>
/// Represents the configuration of the Nebra compiler, which can be loaded from a TOML file. The configuration file
/// (nebra.toml) is used to configure the transpilers behavior, such as the target language, the output directory, and
/// other options.
/// </summary>
public sealed class Config
{
    #region Sections

    /// <summary>
    /// The optional name of the project.
    /// </summary>
    public string? Name { get; set; }
    
    /// <summary>
    /// The optional version of the project.
    /// </summary>
    public string? Version { get; set; }

    /// <summary>
    /// The target version of Lua to transpile to. This is used to determine which language features are available and
    /// how to generate the code. The default value is Lua 5.4.
    /// </summary>
    public LuaVersion Target { get; set; } = LuaVersion.Lua54;

    /// <summary>
    /// The entry Nebra file.
    /// </summary>
    public string? Entry { get; set; }

    /// <summary>
    /// Relative paths of other configuration files to extend. The paths are relative to the current configuration file.
    /// This allows for modular and reusable configurations, where common settings can be defined in a base configuration
    /// file and then extended by other configuration files. A setting is taken from the current file, else from the first
    /// of the extended files that has it. Lists are joined.
    /// </summary>
    public List<string> Extends { get; set; } = [];
    
    /// <summary>
    /// The rule preset to load. Load presets work the same way as extends. First the preset is being loaded. Then
    /// the configuration file is being loaded and overrides the preset.
    /// </summary>
    /// <remarks>
    /// Predefined presets include <b>strict</b> and <b>relaxed</b>.<br/>
    /// <b>strict</b> enables all rules which ensure good code quality like strict nil, disallowing any and default immutability.<br/>
    /// <b>relaxed</b> is normal Lua just added with types. Thats the default loaded preset.
    /// </remarks>
    public string? Preset { get; set; }
    
    /// <summary>
    /// The output directory for the generated Lua code. This is the directory where the transpiled Lua files will be saved. The default value is "out".
    /// </summary>
    public string Output { get; set; } = "out";
    
    /// <summary>
    /// Whether to minify the generated Lua code. If true, the generated code will be minified by removing unnecessary whitespace and comments. The default value is false.
    /// </summary>
    public bool Minify { get; set; } = false;
    
    /// <summary>
    /// Whether to generate documentation for the transpiled code. If true, the transpiler will generate documentation documents based on the Lua comments given.
    /// </summary>
    public bool GenerateDocs { get; set; } = false;
    
    /// <summary>
    /// Whether to generate type declarations for the transpiled code. If true, the transpiler will generate type declaration files based on the types used in the source code and the type annotations given.
    /// </summary>
    public bool GenerateDeclarations { get; set; } = true;

    /// <summary>Writes a <c>.lua.map</c> next to every generated file, mapping its lines to the source.</summary>
    public bool SourceMaps { get; set; }
    
    /// <summary>
    /// A list of relative directories or type declaration files to include in the type universe.
    /// </summary>
    public List<string> Globals { get; set; } = [];
    
    /// <summary>
    /// A list of relative directories or Nebra files to load annotation plugins from.
    /// </summary>
    public List<string> Annotations { get; set; } = [];

    public string Source { get; set; } = "src";

    /// <summary>
    /// The directory the project lives in, which every relative path in the configuration is
    /// resolved against. Set to the directory of <c>nebra.toml</c> when the configuration is loaded
    /// from a file, and to the current directory otherwise. Not part of the file format.
    /// </summary>
    [Tomlyn.Serialization.TomlIgnore]
    public string ProjectRoot { get; set; } = Environment.CurrentDirectory;

    /// <summary>
    /// File contents that take precedence over what is on disk, keyed by full path, so a host such
    /// as the language server can compile text the editor has not saved yet. Not part of the file
    /// format.
    /// </summary>
    [Tomlyn.Serialization.TomlIgnore]
    public IReadOnlyDictionary<string, string> SourceOverrides { get; set; } = new Dictionary<string, string>();

    /// <summary>
    /// Set while an annotation definition file is compiled: its environment (the <c>ir</c>
    /// builder and the shapes it declares itself with) is loaded, annotations are not applied to
    /// it, and it is checked the way the annotation loader reads it.
    /// </summary>
    [Tomlyn.Serialization.TomlIgnore]
    public bool AnnotationFile { get; set; }

    /// <summary>The files the configuration was read from: the <c>nebra.toml</c> and those it extends.</summary>
    [Tomlyn.Serialization.TomlIgnore]
    internal IReadOnlyList<string> Files { get; set; } = [];

    /// <summary>
    /// Reads the source at <paramref name="path"/>, preferring <see cref="SourceOverrides"/> over
    /// the file on disk.
    /// </summary>
    public string ReadSource(string path)
    {
        return SourceOverrides.TryGetValue(Path.GetFullPath(path), out var text) ? text : SourceEncoding.Read(path);
    }

    /// <summary>Whether <see cref="ReadSource"/> has a source for <paramref name="path"/>.</summary>
    public bool SourceExists(string path) => SourceOverrides.ContainsKey(Path.GetFullPath(path)) || File.Exists(path);

    /// <summary>
    /// When true, the project ships only <c>.d.neb</c> declaration files (a "types-only"
    /// package — like a TypeScript <c>@types/*</c> shim). <c>nebra build</c>, <c>compile</c>,
    /// <c>run</c> and <c>test</c> become graceful no-ops; <c>nebra docs</c> still generates.
    /// </summary>
    public bool TypesOnly { get; set; } = false;

    /// <summary>
    /// The global the package's root module is reachable as at runtime, for runtimes where another
    /// package cannot load its files. The package sets it from the exports of its root module, and
    /// a consumer's imports from the package read it instead of loading files.
    /// </summary>
    public string? RuntimeGlobal { get; set; }

    /// <summary>
    /// How the package sets <see cref="RuntimeGlobal"/>: a statement where <c>%name</c> stands for
    /// the quoted global name and <c>%value</c> for the exports, such as
    /// <c>Package.Export(%name, %value)</c>. Assigns <c>_G</c> when not set.
    /// </summary>
    public string? RuntimeExport { get; set; }

    public ScriptsSection Scripts { get; set; } = new();

    public CodeSection Code { get; set; } = new();

    public MangleSection Mangle { get; set; } = new();

    public RulesSection Rules { get; set; } = new();

    public InstallSection Install { get; set; } = new();

    public StdlibSection Stdlib { get; set; } = new();

    public TestSection Test { get; set; } = new();

    public ReflectionSection Reflection { get; set; } = new();

    /// <summary>
    /// Glob → side-name-list mapping that restricts which symbols (annotated
    /// with <c>@side(...)</c>) each source file may reach. Files outside any
    /// glob inherit <see cref="Side.All"/> so the feature is opt-in per
    /// project. Keys are glob patterns like <c>"src/Client/**"</c>; values are
    /// lists of side names (<c>client</c>, <c>server</c>, <c>shared</c>).
    /// </summary>
    public Dictionary<string, List<string>> Sides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// When true, undeclared identifiers are silently treated as <c>any</c>-typed
    /// globals so a fresh per-input compilation in <c>nebra repl</c> can still reach
    /// state from earlier inputs (whose locals/declarations did not survive). Never
    /// loaded from <c>nebra.toml</c> — set programmatically by the REPL host only.
    /// </summary>
    [JsonIgnore] public bool ReplMode { get; set; } = false;

    /// <summary>
    /// The names in each input of the REPL, by its path, that were globals with a value when it ran.
    /// They mean that global even where a member of an enum could be written.
    /// </summary>
    [JsonIgnore] public IReadOnlyDictionary<string, IReadOnlySet<string>> SessionGlobals { get; set; } = new Dictionary<string, IReadOnlySet<string>>();

    /// <summary>
    /// Runtime dependencies. Values are either a string specifier (e.g. <c>"github:owner/repo@v1"</c>)
    /// or an inline table (e.g. <c>{ git = "...", tag = "v1" }</c>). Consumers should feed each
    /// value through <see cref="PackageManager.PackageSpec.FromValue"/> to normalize.
    /// </summary>
    public Dictionary<string, object> Dependencies { get; set; } = new();

    public Dictionary<string, object> DevDependencies { get; set; } = new();

    public Dictionary<string, object> PeerDependencies { get; set; } = new();

    /// <summary>
    /// Asset files to copy to the output directory. Keys are relative paths to the source files, values are relative
    /// paths in the output directory. This is used to include non-Nebra files in the output, such as images, sounds, or
    /// other resources.
    /// </summary>
    public Dictionary<string, string> Assets { get; set; } = new();

    #endregion

    #region IO

    /// <summary>
    /// Loads the configuration of a project from a TOML file and the files it extends. Mistakes are
    /// printed to the standard error stream.
    /// </summary>
    /// <param name="path">The path to the TOML configuration file. This can be an absolute path or a relative path from the current working directory.</param>
    /// <returns>The loaded configuration, or <c>null</c> when the file does not exist or cannot be used.</returns>
    public static Config? LoadFromFile(string path)
    {
        if (!File.Exists(path)) return null;

        try
        {
            var config = ConfigLoader.LoadProject(path, out var warnings);
            foreach (var warning in warnings) Console.Error.WriteLine($"warning: {warning}");
            return config;
        }
        catch (ConfigException exception)
        {
            Console.Error.WriteLine($"Error loading configuration from file '{exception.File}': {exception.Message}");
            return null;
        }
    }

    /// <summary>
    /// Saves the configuration to a TOML file. If the file already exists, it will be overwritten. If an error occurs
    /// during the saving process, false will be returned and the error message will be printed to the standard error
    /// stream.
    /// </summary>
    /// <param name="config">The configuration object to save. This object will be serialized to TOML format and written to the specified file.</param>
    /// <param name="path">The path to the TOML configuration file. This can be an absolute path or a relative path from the current working directory. If the file already exists, it will be overwritten.</param>
    /// <returns>true if the configuration was successfully saved to the file; otherwise, false.</returns>
    public static bool SaveToFile(Config config, string path)
    {
        try
        {
            var toml = TomlSerializer.Serialize(config, ConfigLoader.Options);
            File.WriteAllText(path, toml);
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error saving configuration to file '{path}': {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// A copy whose own settings and lists can be changed without changing this configuration. The
    /// sections are shared.
    /// </summary>
    public Config Clone()
    {
        var clone = (Config)MemberwiseClone();
        clone.Extends = [..Extends];
        clone.Globals = [..Globals];
        clone.Annotations = [..Annotations];
        clone.Sides = new Dictionary<string, List<string>>(Sides, StringComparer.OrdinalIgnoreCase);
        clone.Dependencies = new Dictionary<string, object>(Dependencies);
        clone.DevDependencies = new Dictionary<string, object>(DevDependencies);
        clone.PeerDependencies = new Dictionary<string, object>(PeerDependencies);
        clone.Assets = new Dictionary<string, string>(Assets);
        return clone;
    }

    /// <summary>
    /// A copy for code Nebra runs itself, as <c>nebra run</c>, <c>nebra test</c> and the REPL do. What
    /// <c>import_statement</c>, <c>import_extension</c> and <c>runtime_export</c> ask of the host of the
    /// project does not exist there, so modules are loaded with <c>require</c> and globals are just set.
    /// </summary>
    internal Config RunHere()
    {
        var config = Clone();
        var defaults = new Config();
        config.RuntimeExport = defaults.RuntimeExport;
        config.Code = Code.Copy();
        config.Code.ImportStatement = defaults.Code.ImportStatement;
        config.Code.ImportExtension = defaults.Code.ImportExtension;
        return config;
    }

    /// <summary>Whether the build is written for a host that loads modules its own way, so that Nebra cannot run it.</summary>
    internal bool NeedsHost
    {
        get
        {
            var here = RunHere();
            return (RuntimeExport, Code.ImportStatement, Code.ImportExtension) != (here.RuntimeExport, here.Code.ImportStatement, here.Code.ImportExtension);
        }
    }

    /// <summary>
    /// A copy of the settings that reads code the way <paramref name="author"/> does: with the
    /// target, the options of <c>[code]</c> and the rules its author wrote it for. An annotation
    /// file and what it imports run in the compiler, whatever target and index base the author has.
    /// </summary>
    internal Config WithLanguageOf(Config author)
    {
        var config = Clone();
        config.Rules = author.Rules;
        config.Code = author.Code.Copy();
        if (AnnotationFile) config.Code.IndexBase = Code.IndexBase;
        else config.Target = author.Target;
        return config;
    }

    #endregion
}
