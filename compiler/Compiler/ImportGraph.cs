using Nebra.Compiler.Passes;
using Nebra.IR;

namespace Nebra.Compiler;

/// <summary>An import together with the file it is written in, the module it was resolved to and the package holding that module.</summary>
public sealed record ResolvedImport(PackageContext Package, PreparsedFile File, ImportStmt Import, ResolvedModule Module, PackageContext SourcePackage);

/// <summary>
/// What a module gives to the modules importing it: the symbol behind every exported name, and the
/// package and scope the names are declared in.
/// </summary>
public sealed record ModuleExports(PackageContext Package, ScopeID Scope, IReadOnlyDictionary<string, SymID> Symbols)
{
    /// <summary>Whether the module declares <paramref name="name"/> at all, exported or not.</summary>
    public bool Declares(string name) => Package.Scopes.Lookup(Scope, name, out _);
}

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
    private readonly Dictionary<PreparsedFile, List<ResolvedImport>> _reExports = new();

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
            if (!_reExports.TryGetValue(import.File, out var reExports)) _reExports[import.File] = reExports = [];
            reExports.Add(import);
        }

        foreach (var import in imports) Visit(import);
    }

    /// <summary>Every resolved import of the build, each after the re-exports its names come from.</summary>
    public IReadOnlyList<ResolvedImport> Imports => _ordered;

    /// <summary>The key <see cref="ResolveImportsPass"/> stores the module of an import under.</summary>
    public static string ResolutionKey(PreparsedFile file, ImportStmt import) => $"import_resolved:{file.Filename}:{import.Module.Name}";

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
        foreach (var reExport in _reExports.GetValueOrDefault(import.Module.File!, []))
        {
            if (reExport.Import.Specifiers.Any(specifier => names.Contains((specifier.Alias ?? specifier.Name).Name))) Visit(reExport);
        }

        _ordered.Add(import);
    }
}
