using Nebra.Compiler.Codegen;
using Nebra.Compiler.Passes;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler;

/// <summary>
/// The modules <c>auto_imports</c> names, which every file of the project imports without writing it.
/// Each is the same module everywhere: the one its path leads to from the source directory.
/// </summary>
internal sealed class AutomaticImports
{
    private const string CacheKey = "automatic_imports";

    private readonly record struct Entry(string Module, string Name, string? File);

    private readonly Config _config;
    private readonly ModuleResolver _resolver;
    private readonly List<Entry> _entries;
    private readonly HashSet<string> _needed = new(SourcePaths.Comparer);

    private AutomaticImports(PassContext context)
    {
        _config = context.Config;
        _resolver = ModuleResolver.Of(context);
        _resolver.AutomaticImports = this;
        _entries = _config.Code.AutoImports.Where(entry => !string.IsNullOrWhiteSpace(entry)).DistinctBy(ModuleOf).Select(Normalized)
            .Select(module => new Entry(module, NameOf(module), _resolver.FindOwnSource(module, _resolver.ProjectImporter)))
            .ToList();
        if (_config.Code.AutoImportsEmit) CollectNeeded(context);
    }

    /// <summary>The automatic imports of the project that is built.</summary>
    public static AutomaticImports Of(PassContext context)
    {
        if (context.Cache.TryGetValue(CacheKey, out var cached) && cached is AutomaticImports imports) return imports;

        imports = new AutomaticImports(context);
        context.Cache[CacheKey] = imports;
        return imports;
    }

    /// <summary>
    /// Adds the imports to the top of <paramref name="file"/>. A file these modules need to be loaded
    /// themselves gets none, as they would load each other in a circle, and a name the file declares
    /// itself keeps that meaning.
    /// </summary>
    public void AddTo(PreparsedFile file, IDAlloc<NodeID> nodes)
    {
        if (_entries.Count == 0 || file.IsDeclarationFile || _needed.Contains(Path.GetFullPath(file.Filename))) return;

        var declared = file.Hir.Body.SelectMany(NamesDeclaredBy).ToHashSet(StringComparer.Ordinal);
        var span = new TextSpan(file.Filename, 1, 1, 1, 1);
        var isCompiled = _config.Code.AutoImportsEmit && !IsInLibrary(file.Filename);
        file.Hir.Body.InsertRange(0, _entries
            .Where(entry => !declared.Contains(entry.Name) && !IsSameFile(entry.File, file.Filename))
            .Select(entry => new ImportStmt(nodes.Next(), span, ImportKind.Namespace, new NameRef(entry.Module, span))
            {
                Alias = new NameRef(entry.Name, span),
                IsTypeOnly = !isCompiled,
                IsAutomatic = true,
            }));
    }

    /// <summary>The module of the list known as <paramref name="name"/> that <paramref name="file"/> does not get because the module needs the file itself, if there is one.</summary>
    public string? WithheldFrom(string file, string name) =>
        _needed.Contains(Path.GetFullPath(file)) ? _entries.Find(entry => entry.Name == name && !IsSameFile(entry.File, file)).Module : null;

    private static string Normalized(string entry)
    {
        var module = entry.Trim().Replace('\\', '/');
        if (module.EndsWith(".neb", StringComparison.OrdinalIgnoreCase)) module = module[..^4];
        return module.StartsWith("./", StringComparison.Ordinal) ? module[2..] : module;
    }

    /// <summary>The module <paramref name="entry"/> names, the same for every way to write its path.</summary>
    public static string ModuleOf(string entry)
    {
        var module = Normalized(entry);
        return module.EndsWith("/init", StringComparison.Ordinal) ? module[..^"/init".Length] : module;
    }

    /// <summary>The name a module is known by: the last part of its path, or the one before for the <c>init</c> or <c>Index</c> of a directory.</summary>
    public static string NameOf(string entry)
    {
        var parts = Normalized(entry).Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count > 1 && parts[^1].ToLowerInvariant() is "index" or "init") parts.RemoveAt(parts.Count - 1);

        var name = string.Concat((parts.LastOrDefault() ?? "_").Select(character => char.IsLetterOrDigit(character) ? character : '_'));
        return char.IsDigit(name[0]) ? "_" + name : name;
    }

    private static IEnumerable<string> NamesDeclaredBy(Stmt statement) => ((statement as ExportStmt)?.Declaration ?? statement) switch
    {
        InterfaceDecl declaration => [declaration.Name.Name],
        var declaration => VariableUsage.NamesBoundBy(declaration).Select(name => name.Name),
    };

    private static bool IsSameFile(string? first, string second) => first != null && SourcePaths.Comparer.Equals(first, Path.GetFullPath(second));

    private bool IsInLibrary(string file) =>
        _config.Code.Libs.Any(library => SourcePaths.IsInside(file, Path.Combine(_config.ProjectRoot, library)));

    /// <summary>Collects the modules named in the list and every module of the project these load, directly or not.</summary>
    private void CollectNeeded(PassContext context)
    {
        var sources = context.Pkgs.SelectMany(package => package.Files).Where(file => Path.IsPathRooted(file.Filename))
            .DistinctBy(file => Path.GetFullPath(file.Filename)).ToDictionary(file => Path.GetFullPath(file.Filename), SourcePaths.Comparer);
        var pending = new Queue<string>(_entries.Select(entry => entry.File).OfType<string>());
        while (pending.TryDequeue(out var path))
        {
            if (!_needed.Add(path)) continue;

            var file = sources.GetValueOrDefault(path) ?? SourceLoader.Load(path, _config.ReadSource(path), new IDAlloc<NodeID>(), new DiagnosticsBag(), _config);
            foreach (var import in file?.Hir.ImportsWhenLoaded.Where(import => !import.IsTypeImport) ?? [])
            {
                foreach (var module in GlobImports.ModulesOf(import, path, _resolver.SourceRootOf(path)))
                {
                    if (_resolver.FindOwnSource(module, path) is { } needed) pending.Enqueue(needed);
                }
            }
        }
    }
}
