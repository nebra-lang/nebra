using System.Text.RegularExpressions;
using Nebra.Runtime;

namespace Nebra.Compiler.Annotations;

/// <summary>
/// Target kinds an annotation can be applied to. Must match the <c>AnnotationTarget</c>
/// enum declared in the Nebra stdlib (see <c>stdlib/annotation.d.neb</c>).
/// </summary>
public enum AnnotationTargetKind
{
    Function,
    LocalFunction,
    Variable,
    Parameter,
    Enum,
    EnumMember,
    Class,
    ClassMethod,
    ClassField,
    ClassConstructor,
    ClassAccessor,
    Interface,
    InterfaceMethod,
    InterfaceField,
    Extend,
    ExtensionMethod,
}

/// <summary>One parameter an annotation declares in its <c>params</c>.</summary>
public sealed class AnnotationParamSpec(string name, string typeName, object? defaultValue, bool required)
{
    public string Name { get; } = name;

    /// <summary>One of <see cref="AnnotationArguments.TypeNames"/>.</summary>
    public string TypeName { get; } = typeName;

    public object? DefaultValue { get; } = defaultValue;
    public bool Required { get; } = required;

    /// <summary>The place of the name in <c>params</c>, or null for a parameter of an annotation the compiler brings along.</summary>
    public Diagnostics.TextSpan? Span { get; init; }
}

/// <summary>The Lua an annotation file, or a module it imports, was compiled to, with the source line of each of its lines.</summary>
public sealed record AnnotationModule(string Path, string Lua, int[] LineSources);

/// <summary>
/// An annotation as its file defines it. Made by <see cref="Passes.ResolveAnnotationsPass"/> and
/// run by <see cref="Passes.ApplyAnnotationsPass"/>.
/// </summary>
/// <param name="modules">The modules the file imports, directly or through others.</param>
/// <param name="imports">For each file, the path every module name it imports resolves to.</param>
public sealed partial class AnnotationDefinition(
    string name,
    HashSet<AnnotationTargetKind> targets,
    List<AnnotationParamSpec> parameters,
    AnnotationModule file,
    IReadOnlyList<AnnotationModule> modules,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> imports)
{
    private const string ChunkName = "=annotation-";

    public string Name { get; } = name;

    /// <summary>Everything the annotation may be written on.</summary>
    public HashSet<AnnotationTargetKind> Targets { get; } = targets;

    public List<AnnotationParamSpec> Parameters { get; } = parameters;

    public string SourcePath { get; } = file.Path;

    /// <summary>
    /// Calls <c>apply</c> in a Lua state of its own and returns its answer. An <paramref name="error"/>
    /// names the line of the annotation file it was raised in.
    /// </summary>
    public object? Apply(object target, object arguments, string projectRoot, out string? error)
    {
        using var runtime = NebraRuntime.CreateSandboxed();
        List<AnnotationModule> files = [file, .. modules];
        var chunks = files.Select((_, index) => ChunkName + index).ToList();
        var sources = modules.Select((module, index) => (module.Path, module.Lua, chunks[index + 1]));

        error = runtime.InstallModules(file.Path, sources, imports) ?? runtime.LoadExport(file.Lua, chunks[0], "apply");
        var answer = error == null ? runtime.CallGlobalFunction("__nebra_apply", [target, arguments], out error) : null;
        if (error != null) error = Position().Replace(error, match => PlaceOf(match, files, projectRoot));
        return answer;
    }

    private static string PlaceOf(Match position, List<AnnotationModule> files, string projectRoot)
    {
        var module = files[int.Parse(position.Groups["file"].Value)];
        var line = int.Parse(position.Groups["line"].Value);
        var source = line <= module.LineSources.Length ? module.LineSources[line - 1] : 0;
        var path = System.IO.Path.GetRelativePath(projectRoot, module.Path).Replace('\\', '/');
        return source > 0 ? $"{path}:{source}:" : $"{path}:";
    }

    [GeneratedRegex("annotation-(?<file>[0-9]+):(?<line>[0-9]+):")]
    private static partial Regex Position();
}

/// <summary>
/// What applying one annotation to a declaration produced: the declaration as the annotation
/// received it and the statements it was replaced with. Recorded so tooling can show what an
/// annotation expands to.
/// </summary>
public sealed record AnnotationExpansion(Nebra.IR.Annotation Annotation, Nebra.IR.Decl Target, IReadOnlyList<Nebra.IR.Stmt> Result)
{
    public const string CacheKey = "AnnotationExpansions";
}

/// <summary>
/// Build-scoped registry of all annotations discovered from <c>Config.Annotations</c>.
/// Stored in <c>PassContext.Cache</c> under <see cref="CacheKey"/>.
/// </summary>
public sealed class AnnotationRegistry
{
    public const string CacheKey = "Annotations";

    private readonly Dictionary<string, AnnotationDefinition> _byName = new(StringComparer.Ordinal);

    /// <summary>The names of the annotation files with errors, whose uses are not reported as well.</summary>
    public HashSet<string> Unusable { get; } = [];

    public bool TryAdd(AnnotationDefinition def) => _byName.TryAdd(def.Name, def);

    public bool TryGet(string name, out AnnotationDefinition def)
    {
        var found = _byName.TryGetValue(name, out var d);
        def = d!;
        return found;
    }

    public IReadOnlyCollection<AnnotationDefinition> All => _byName.Values;

    public int Count => _byName.Count;
}
