using Nebra.Compiler.Passes;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;
using Nebra.PackageManager;
using Nebra.Syntax;

namespace Nebra.Compiler;

public enum ModuleKind
{
    NebraSource,
    Declaration,
    DeclareModule
}

public sealed class ResolvedModule
{
    public ModuleKind Kind { get; init; }
    public PreparsedFile? File { get; init; }
    public DeclareModuleDecl? DeclareModule { get; init; }
    public string? FilePath { get; init; }

    /// <summary>
    /// The global the module's package is reachable as at runtime, when the module belongs to an
    /// installed package with a <c>runtime_global</c> and is imported from outside that package.
    /// </summary>
    public string? RuntimeGlobal { get; init; }

    /// <summary>The name of the package <see cref="RuntimeGlobal"/> belongs to.</summary>
    public string? RuntimePackage { get; init; }

    /// <summary>Whether the module is the root module of its package, the one its global holds.</summary>
    public bool IsPackageRoot { get; init; }
}

internal sealed class ModuleResolver(Config config, PackageSettings packages)
{
    private const string CacheKey = "module_resolver";

    private readonly string _sourceRoot = Path.GetFullPath(Path.Combine(config.ProjectRoot, config.Source));
    private readonly Dictionary<string, ResolvedModule> _cache = new();

    /// <summary>The imports a file of the project gets when it is loaded because another one imports it.</summary>
    public AutomaticImports? AutomaticImports { get; set; }

    /// <summary>Stands for an importing file in the source directory, for modules named by the configuration.</summary>
    public string ProjectImporter => Path.Combine(_sourceRoot, "nebra.toml");

    /// <summary>The resolver of the project that is built.</summary>
    public static ModuleResolver Of(PassContext context)
    {
        if (context.Cache.TryGetValue(CacheKey, out var cached) && cached is ModuleResolver resolver) return resolver;

        resolver = new ModuleResolver(context.Config, PackageSettings.Of(context.Cache, context.Config));
        context.Cache[CacheKey] = resolver;
        return resolver;
    }

    public ResolvedModule? Resolve(string moduleName, string? importerPath,
        List<PackageContext> pkgs, DiagnosticsBag diag, IDAlloc<NodeID> nodeAlloc)
    {
        // A bare module name resolves relative to the importing file first, so the
        // same name means different modules in different directories: a dependency's
        // internal `import { X } from "types"` must not be served the consumer's own
        // `src/types.neb`. Keying the cache on the importer's directory keeps each
        // module's neighbourhood to itself.
        var cacheKey = ImporterDirectory(importerPath) + "\0" + moduleName;
        if (_cache.TryGetValue(cacheKey, out var cached))
            return cached;

        var result = DoResolve(moduleName, importerPath, pkgs, diag, nodeAlloc);
        if (result != null)
        {
            result = WithRuntimeGlobal(result, importerPath);
            _cache[cacheKey] = result;
        }
        return result;
    }

    /// <summary>
    /// Marks a module of an installed package that is reachable through a <c>runtime_global</c>,
    /// when the import comes from outside that package. Imports inside the package keep loading
    /// its files.
    /// </summary>
    private ResolvedModule WithRuntimeGlobal(ResolvedModule resolved, string? importerPath)
    {
        if (resolved.FilePath == null) return resolved;

        var file = Path.GetFullPath(resolved.FilePath);
        foreach (var package in packages.Packages)
        {
            var global = package.Manifest?.RuntimeGlobal;
            if (string.IsNullOrWhiteSpace(global)) continue;

            var root = Path.GetFullPath(package.RootPath);
            if (!IsInside(file, root) || (importerPath != null && IsInside(Path.GetFullPath(importerPath), root))) continue;

            var sourceRoot = Path.GetFullPath(Path.Combine(root, package.Manifest?.Source ?? "."));
            var isRoot = Path.GetDirectoryName(file) == sourceRoot && Path.GetFileName(file) is "init.neb" or "init.d.neb"
                || resolved.DeclareModule?.ModuleName.Name is { } declared && (declared == package.InstalledName || declared == package.Name);
            return new ResolvedModule
            {
                Kind = resolved.Kind, File = resolved.File, DeclareModule = resolved.DeclareModule, FilePath = resolved.FilePath,
                RuntimeGlobal = global, RuntimePackage = package.Name, IsPackageRoot = isRoot,
            };
        }

        return resolved;
    }

    /// <summary>
    /// The Lua file the runtime loads <paramref name="moduleName"/> from, when the module is Nebra
    /// source of an installed package and the package ships without that file. <c>null</c> when
    /// there is nothing to miss, and for the package's own imports, which its author has to answer for.
    /// </summary>
    public string? MissingLuaFile(string moduleName, ResolvedModule resolved, string importerPath)
    {
        if (resolved is not { Kind: ModuleKind.NebraSource, RuntimeGlobal: null, FilePath: { } file }) return null;

        var modules = Path.GetFullPath(Path.Combine(config.ProjectRoot, InstalledPackages.ModulesDirName));
        if (!IsInside(Path.GetFullPath(file), modules) || IsInside(Path.GetFullPath(importerPath), modules)) return null;

        var single = Path.Combine(modules, moduleName + ".lua");
        var directory = Path.Combine(modules, moduleName, "init.lua");
        if (File.Exists(single) || File.Exists(directory)) return null;

        return Path.GetRelativePath(config.ProjectRoot, Path.GetFileName(file) == "init.neb" && !IsInit(moduleName) ? directory : single);
    }

    private static bool IsInside(string path, string root)
    {
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static string ImporterDirectory(string? importerPath)
    {
        if (string.IsNullOrEmpty(importerPath)) return "";
        try { return Path.GetDirectoryName(Path.GetFullPath(importerPath)) ?? ""; }
        catch { return ""; }
    }

    private ResolvedModule? DoResolve(string moduleName, string? importerPath,
        List<PackageContext> pkgs, DiagnosticsBag diag, IDAlloc<NodeID> nodeAlloc)
    {
        if (moduleName.EndsWith(".neb"))
            moduleName = moduleName[..^4];

        if (!SourcePaths.CanNameFile(moduleName)) return FindDeclareModule(moduleName, pkgs);

        if (FindOwnSource(moduleName, importerPath) == null)
        {
            if ((FindDeclareModule(moduleName, pkgs) ?? FindDeclareModule(OtherNameOf(moduleName), pkgs)) is { } declared) return declared;
            if (ResolveInsideInstalledPackage(moduleName, pkgs, diag, nodeAlloc) is { } inPackage) return inPackage;
        }

        var searchDirs = BuildSearchPaths(importerPath);

        foreach (var dir in searchDirs)
        {
            var dnebra = Path.GetFullPath(Path.Combine(dir, moduleName + ".d.neb"));
            if (config.SourceExists(dnebra))
            {
                var file = LoadAndInject(dnebra, pkgs, diag, nodeAlloc);
                if (file != null)
                    return new ResolvedModule { Kind = ModuleKind.Declaration, File = file, FilePath = dnebra };
            }

            var nebra = Path.GetFullPath(Path.Combine(dir, moduleName + ".neb"));
            if (config.SourceExists(nebra))
            {
                var file = LoadAndInject(nebra, pkgs, diag, nodeAlloc);
                if (file != null)
                    return new ResolvedModule { Kind = ModuleKind.NebraSource, File = file, FilePath = nebra };
            }

            var dnebraIdx = Path.GetFullPath(Path.Combine(dir, moduleName, "init.d.neb"));
            if (config.SourceExists(dnebraIdx))
            {
                var file = LoadAndInject(dnebraIdx, pkgs, diag, nodeAlloc);
                if (file != null)
                    return new ResolvedModule { Kind = ModuleKind.Declaration, File = file, FilePath = dnebraIdx };
            }

            var nebraIdx = Path.GetFullPath(Path.Combine(dir, moduleName, "init.neb"));
            if (config.SourceExists(nebraIdx))
            {
                var file = LoadAndInject(nebraIdx, pkgs, diag, nodeAlloc);
                if (file != null)
                    return new ResolvedModule { Kind = ModuleKind.NebraSource, File = file, FilePath = nebraIdx };
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves a module that lives inside an installed package's own source directory. The
    /// generic search treats <c>nebra_modules/</c> as a flat root, which only finds a package
    /// whose code sits at its root; a package that keeps its code where its own manifest says
    /// (<c>source = "src"</c>, say) is invisible to it. The bare package name resolves to that
    /// directory's <c>init</c>, and <c>&lt;pkg&gt;/&lt;rest&gt;</c> to the file below it.
    /// </summary>
    private ResolvedModule? ResolveInsideInstalledPackage(string moduleName, List<PackageContext> pkgs,
        DiagnosticsBag diag, IDAlloc<NodeID> nodeAlloc)
    {
        var slash = moduleName.IndexOf('/');
        if (slash > 0 && moduleName[0] == '@') slash = moduleName.IndexOf('/', slash + 1);

        var head = slash < 0 ? moduleName : moduleName[..slash];
        var rest = slash < 0 ? "init" : moduleName[(slash + 1)..];

        foreach (var pkg in packages.Packages)
        {
            if (!string.Equals(pkg.InstalledName, head, StringComparison.Ordinal)
                && !string.Equals(pkg.Name, head, StringComparison.Ordinal)) continue;

            var source = pkg.Manifest?.Source;
            if (string.IsNullOrWhiteSpace(source) || source == ".") continue;

            var sourceRoot = Path.GetFullPath(Path.Combine(pkg.RootPath, source));
            if (!Directory.Exists(sourceRoot)) continue;

            foreach (var (candidate, kind) in new[]
                     {
                         (Path.GetFullPath(Path.Combine(sourceRoot, rest + ".d.neb")), ModuleKind.Declaration),
                         (Path.GetFullPath(Path.Combine(sourceRoot, rest + ".neb")), ModuleKind.NebraSource),
                         (Path.GetFullPath(Path.Combine(sourceRoot, rest, "init.d.neb")), ModuleKind.Declaration),
                         (Path.GetFullPath(Path.Combine(sourceRoot, rest, "init.neb")), ModuleKind.NebraSource),
                     })
            {
                if (!File.Exists(candidate)) continue;

                var file = LoadAndInject(candidate, pkgs, diag, nodeAlloc);
                if (file != null)
                    return new ResolvedModule { Kind = kind, File = file, FilePath = candidate };
            }
        }

        return null;
    }

    private List<string> BuildSearchPaths(string? importerPath)
    {
        var paths = new List<string>();

        if (importerPath != null)
        {
            var importerDir = Path.GetDirectoryName(Path.GetFullPath(importerPath));
            if (importerDir != null) paths.Add(importerDir);
        }

        var sourceRoot = SourceRootOf(importerPath);
        if (Directory.Exists(sourceRoot))
            paths.Add(sourceRoot);

        var modulesDir = Path.GetFullPath(Path.Combine(config.ProjectRoot, InstalledPackages.ModulesDirName));
        if (Directory.Exists(modulesDir))
            paths.Add(modulesDir);

        if (packages.PackageOf(importerPath) is { Manifest: { } manifest } package)
            paths.AddRange(ExistingDirectories(package.RootPath, manifest.Code.Libs.Concat(manifest.Globals)));

        paths.AddRange(ExistingDirectories(config.ProjectRoot, config.Code.Libs.Concat(config.Globals)));
        return paths;
    }

    private static IEnumerable<string> ExistingDirectories(string root, IEnumerable<string> entries) =>
        entries.Select(entry => Path.GetFullPath(Path.Combine(root, entry))).Where(Directory.Exists);

    /// <summary>
    /// The source directory imports of <paramref name="importerPath"/> start from: that of the
    /// installed package the file belongs to, and that of the project for its own files.
    /// </summary>
    public string SourceRootOf(string? importerPath) =>
        packages.PackageOf(importerPath) is { } package ? Path.GetFullPath(Path.Combine(package.RootPath, package.Manifest?.Source ?? ".")) : _sourceRoot;

    /// <summary>
    /// The source file of the importing project or package that <paramref name="moduleName"/> names, if
    /// it is one. The runtime loads that file, so it wins over a library that declares a module of the
    /// same name. A declaration file next to the source describes it and is found the usual way.
    /// </summary>
    public string? FindOwnSource(string moduleName, string? importerPath)
    {
        if (!SourcePaths.CanNameFile(moduleName)) return null;

        return new[] { ImporterDirectory(importerPath), SourceRootOf(importerPath) }
            .Where(directory => directory.Length > 0)
            .SelectMany(directory => new[] { Path.Combine(directory, moduleName), Path.Combine(directory, moduleName, "init") })
            .Where(module => config.SourceExists(Path.GetFullPath(module + ".neb")) && !config.SourceExists(Path.GetFullPath(module + ".d.neb")))
            .Select(module => Path.GetFullPath(module + ".neb"))
            .FirstOrDefault();
    }

    private static bool IsInit(string moduleName) => moduleName.EndsWith("/init", StringComparison.Ordinal);

    /// <summary>The second name of a module: that of a directory for its <c>init</c>, and the other way around.</summary>
    private static string OtherNameOf(string moduleName) => IsInit(moduleName) ? moduleName[..^"/init".Length] : moduleName + "/init";

    private static ResolvedModule? FindDeclareModule(string moduleName, List<PackageContext> pkgs)
    {
        foreach (var pkg in pkgs)
        {
            foreach (var file in pkg.Files)
            {
                foreach (var stmt in file.Hir.Body)
                {
                    if (stmt is DeclareModuleDecl dmd && dmd.ModuleName.Name == moduleName)
                    {
                        return new ResolvedModule
                        {
                            Kind = ModuleKind.DeclareModule,
                            DeclareModule = dmd,
                            File = file,
                            FilePath = file.Filename
                        };
                    }
                }
            }
        }
        return null;
    }

    private PreparsedFile? LoadAndInject(string filePath, List<PackageContext> pkgs,
        DiagnosticsBag diag, IDAlloc<NodeID> nodeAlloc)
    {
        foreach (var existingPkg in pkgs)
        {
            var existing = existingPkg.Files.FirstOrDefault(f => Path.GetFullPath(f.Filename) == filePath);
            if (existing != null) return existing;
        }

        var targetPkg = pkgs.FirstOrDefault();
        if (targetPkg == null) return null;

        string source;
        try { source = config.ReadSource(filePath); }
        catch { return null; }

        var settings = packages.For(filePath);
        var file = SourceLoader.Load(filePath, source, nodeAlloc, diag, settings)
            ?? new PreparsedFile(filePath, source) { Settings = settings, Hir = new IRScript(nodeAlloc.Next(), TextSpan.Empty), HasSyntaxErrors = true };
        if (packages.PackageOf(filePath) == null) AutomaticImports?.AddTo(file, nodeAlloc);
        targetPkg.Files.Add(file);
        return file;
    }
}
