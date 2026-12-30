using Nebra.Compiler.Passes;
using Nebra.IR;

namespace Nebra.Compiler;

/// <summary>An import together with the file it is written in, the module it was resolved to and the package holding that module.</summary>
public sealed record ResolvedImport(PackageContext Package, PreparsedFile File, ImportStmt Import, ResolvedModule Module, PackageContext SourcePackage)
{
    /// <summary>
    /// The <c>declare module</c> describing the imported module, if there is one. A declaration file
    /// next to the code may leave out the path in the name of its only module.
    /// </summary>
    public DeclareModuleDecl? DeclaredModule { get; } = Module.DeclareModule ?? DeclaredIn(Module, Import.Module.Name);

    private static DeclareModuleDecl? DeclaredIn(ResolvedModule module, string name)
    {
        if (module.Kind != ModuleKind.Declaration) return null;

        var body = module.File!.Hir.Body;
        var declared = body.OfType<DeclareModuleDecl>().ToList();
        var isOnlyModule = declared.Count == body.Count && declared.DistinctBy(candidate => candidate.ModuleName.Name).Count() == 1;
        return declared.FirstOrDefault(candidate => isOnlyModule || candidate.ModuleName.Name == name);
    }
}

/// <summary>
/// What a module gives to the modules importing it: the symbol behind every exported name, and the
/// package and scope the names are declared in.
/// </summary>
public sealed record ModuleExports(PackageContext Package, ScopeID Scope, IReadOnlyDictionary<string, SymID> Symbols)
{
    /// <summary>Whether the module declares <paramref name="name"/> at all, exported or not.</summary>
    public bool Declares(string name) => Package.Scopes.Lookup(Scope, name, out _);
}

/// <summary>A module imported as a whole under the path <paramref name="Name"/>, with the exports that exist at runtime.</summary>
/// <param name="Name">The path as the import writes it.</param>
/// <param name="Exports">Everything the module gives, types included.</param>
/// <param name="Members">The exports that exist at runtime.</param>
/// <param name="Table">The type of a table with these members.</param>
/// <param name="IsComplete">Whether the module is known to be such a table and nothing more.</param>
public sealed record ImportedModule(string Name, ModuleExports Exports, IReadOnlyDictionary<string, Symbol> Members, TypID Table, bool IsComplete);

/// <summary>
/// The imports of a build in the order types have to travel through them: an import follows the
/// re-exports its names come from. A name passed on by several modules is then complete in one
/// walk, whatever order the files are read in.
/// </summary>
public sealed class ImportGraph
{
    private const string CacheKey = "import_graph";

    private readonly List<ResolvedImport> _ordered = [];
    private readonly HashSet<ResolvedImport> _visited = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(PreparsedFile File, string? DeclaredModule), List<ResolvedImport>> _reExports = new();
    private readonly ILookup<PackageContext, ResolvedImport> _writtenIn;
    private readonly ILookup<PackageContext, ResolvedImport> _takenFrom;

    private ImportGraph(PassContext context)
    {
        var packages = new Dictionary<PreparsedFile, PackageContext>();
        foreach (var package in context.Pkgs)
        {
            foreach (var file in package.Files) packages[file] = package;
        }

        var imports = new List<ResolvedImport>();
        foreach (var package in context.Pkgs)
        {
            foreach (var file in package.Files)
            {
                foreach (var import in file.Hir.Imports)
                {
                    if (!context.Cache.TryGetValue(ResolutionKey(file, import), out var cached) || cached is not ResolvedModule { File: { } source } module) continue;

                    imports.Add(new ResolvedImport(package, file, import, module, packages.GetValueOrDefault(source, package)));
                }
            }
        }

        foreach (var import in imports.Where(import => import.Import.IsReExport))
        {
            var module = import.File.Hir.Body.OfType<DeclareModuleDecl>().FirstOrDefault(module => module.Imports.Contains(import.Import));
            var key = (import.File, module?.ModuleName.Name);
            if (!_reExports.TryGetValue(key, out var reExports)) _reExports[key] = reExports = [];
            reExports.Add(import);
        }

        foreach (var import in imports) Visit(import);
        _writtenIn = _ordered.ToLookup(import => import.Package);
        _takenFrom = _ordered.ToLookup(import => import.SourcePackage);
    }

    /// <summary>Every resolved import of the build, each after the re-exports its names come from.</summary>
    public IReadOnlyList<ResolvedImport> Imports => _ordered;

    /// <summary>The imports written in <paramref name="package"/>, in the order of <see cref="Imports"/>.</summary>
    public IEnumerable<ResolvedImport> WrittenIn(PackageContext package) => _writtenIn[package];

    /// <summary>The imports that take names from <paramref name="package"/>, in the order of <see cref="Imports"/>.</summary>
    public IEnumerable<ResolvedImport> TakenFrom(PackageContext package) => _takenFrom[package];

    /// <summary>The key <see cref="ResolveImportsPass"/> stores the module of an import under.</summary>
    public static string ResolutionKey(PreparsedFile file, ImportStmt import) =>
        $"import_resolved:{file.Filename}:{(import.IsAutomatic ? "auto:" : "")}{import.Module.Name}";

    /// <summary>The graph a build left in its <paramref name="cache"/>, or null when it did not get that far.</summary>
    public static ImportGraph? In(IReadOnlyDictionary<string, object> cache) => cache.GetValueOrDefault(CacheKey) as ImportGraph;

    /// <summary>The graph of the build, put together on first use once every import is resolved.</summary>
    public static ImportGraph Of(PassContext context)
    {
        if (context.Cache.TryGetValue(CacheKey, out var cached) && cached is ImportGraph graph) return graph;

        graph = new ImportGraph(context);
        context.Cache[CacheKey] = graph;
        return graph;
    }

    private void Visit(ResolvedImport import)
    {
        if (!_visited.Add(import)) return;

        var names = import.Import.Specifiers.Select(specifier => specifier.Name.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var reExport in _reExports.GetValueOrDefault((import.Module.File!, import.DeclaredModule?.ModuleName.Name), []))
        {
            if (reExport.Import.Specifiers.Any(specifier => names.Contains((specifier.Alias ?? specifier.Name).Name))) Visit(reExport);
        }

        _ordered.Add(import);
    }
}
