using System.Collections.Concurrent;
using Nebra.Compiler.Annotations;
using Nebra.Compiler.Declarations;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;
using Nebra.PackageManager;
using Nebra.Syntax;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Build-scoped pass that compiles the annotation files of the project and its packages and
/// registers what they define in an <see cref="AnnotationRegistry"/> on <c>PassContext.Cache</c>,
/// where <see cref="ApplyAnnotationsPass"/> finds it. An annotation file is checked like any
/// other, in the environment of annotations, and its problems are reported where they are.
/// </summary>
public sealed class ResolveAnnotationsPass() : Pass(PassName, PassScope.PerBuild)
{
    public const string PassName = "ResolveAnnotations";

    private readonly HashSet<string> _loaded = new(SourcePaths.Comparer);
    private readonly HashSet<(string, DiagnosticCode, string)> _reported = [];

    public override bool Run(PassContext context)
    {
        _loaded.Clear();
        _reported.Clear();
        var registry = new AnnotationRegistry();
        context.Cache[AnnotationRegistry.CacheKey] = registry;

        foreach (var entry in context.Config.Annotations)
        {
            var path = Path.GetFullPath(Path.Combine(context.Config.ProjectRoot, entry));
            if (Directory.Exists(path)) LoadDirectory(context, registry, Directory.EnumerateFiles(path, "*.neb", SearchOption.AllDirectories), context.Config, isOwn: true);
            else if (File.Exists(path)) LoadAnnotationFile(context, registry, path, context.Config, isOwn: true);
            else context.Diag.Report(TextSpan.Empty, DiagnosticCode.ErrAnnotationPathNotFound, entry);
        }

        foreach (var package in PackagesOf(context))
        {
            var roots = package.AnnotationRoots.Count > 0 ? package.AnnotationRoots : [package.RootPath];
            foreach (var root in roots.Where(Directory.Exists))
                LoadDirectory(context, registry, InstalledPackages.EnumerateFilesSafely(root, "*.neb"), package.Manifest ?? new Config(), isOwn: false);
        }

        return true;
    }

    private static IReadOnlyList<InstalledPackage> PackagesOf(PassContext context) =>
        context.Cache.GetValueOrDefault(InstalledPackages.CacheKey) as IReadOnlyList<InstalledPackage> ?? InstalledPackages.Discover(context.Config.ProjectRoot);

    private void LoadDirectory(PassContext context, AnnotationRegistry registry, IEnumerable<string> files, Config author, bool isOwn)
    {
        foreach (var file in files.Where(file => !PreparsedFile.IsDeclarationPath(file) && LooksLikeAnnotationFile(file, isOwn)).Order(StringComparer.Ordinal))
            LoadAnnotationFile(context, registry, file, author, isOwn);
    }

    /// <summary>
    /// Cheap textual heuristic that tells annotation files from the helper modules next to them,
    /// and avoids compiling every <c>.neb</c> file in a package. An annotation file exports an
    /// <c>annotation</c> table and an <c>apply</c> function. A file of the project that cannot be
    /// read counts as one, so that this is reported.
    /// </summary>
    internal static bool LooksLikeAnnotationFile(string path, bool isOwn)
    {
        try
        {
            return LooksLikeAnnotationSource(SourceEncoding.Read(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return isOwn;
        }
    }

    public static bool LooksLikeAnnotationSource(string text)
    {
        return text.Contains("export local annotation", StringComparison.Ordinal)
            || text.Contains("export function apply", StringComparison.Ordinal)
            || text.Contains("export local function apply", StringComparison.Ordinal);
    }

    /// <summary>The outcome of compiling one annotation file: what it defines, unless it has errors, and what there is to report.</summary>
    private sealed record AnnotationLoad(AnnotationDefinition? Definition, IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyDictionary<string, string> Dependencies)
    {
        /// <summary>Whether every module the file imported still reads as it did when it was compiled.</summary>
        public bool IsCurrent() => Dependencies.All(dependency => ReadsAs(dependency.Key, dependency.Value));

        private static bool ReadsAs(string path, string source)
        {
            try
            {
                return SourceEncoding.Read(path) == source;
            }
            catch (IOException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Compiled annotation files, keyed by everything the compilation depends on. Annotation
    /// files change rarely, and a long-running process such as the language server would
    /// otherwise compile each of them again on every build.
    /// </summary>
    private static readonly ConcurrentDictionary<string, AnnotationLoad> Loads = new(StringComparer.Ordinal);

    /// <summary>
    /// Compiles the file at <paramref name="path"/>, written under the settings of
    /// <paramref name="author"/>. What is no error in a package concerns only its author.
    /// </summary>
    private void LoadAnnotationFile(PassContext context, AnnotationRegistry registry, string path, Config author, bool isOwn)
    {
        if (!_loaded.Add(path)) return;

        string source;
        try
        {
            source = SourceEncoding.Read(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            context.Diag.Report(TextSpan.Empty, DiagnosticCode.ErrAnnotationFileUnreadable, path, exception.Message);
            return;
        }

        var config = EnvironmentOf(context.Config, author);
        var key = string.Join("\0", path, source, config.ProjectRoot, config.Code.ConcatOperator, config.Code.StringInterpolation, config.Code.AltBooleanOperators,
            config.Code.Semicolons, config.Code.StripUnused, string.Join(",", config.Code.Libs),
            config.Rules.StrictNil, config.Rules.ImmutableDefault, config.Rules.DeepFreeze, config.Rules.ExhaustiveMatch);
        if (!Loads.TryGetValue(key, out var load) || !load.IsCurrent()) load = Loads[key] = Compile(path, source, config);

        foreach (var diagnostic in load.Diagnostics)
        {
            var isNew = _reported.Add((diagnostic.Span.ToString(), diagnostic.Code, diagnostic.Message));
            if (isNew && (isOwn || diagnostic.Level == DiagnosticLevel.Error)) context.Diag.Add(diagnostic);
        }

        if (load.Definition == null)
            registry.Unusable.Add(Path.GetFileNameWithoutExtension(path));
        else if (!registry.TryAdd(load.Definition) && registry.TryGet(load.Definition.Name, out var existing))
            context.Diag.Report(StartOf(path), DiagnosticCode.ErrAnnotationDuplicateName, load.Definition.Name, Relative(context, existing.SourcePath), Relative(context, path));
    }

    private static TextSpan StartOf(string path) => new(path, 1, 1, 1, 1);

    private static string Relative(PassContext context, string path) => Path.GetRelativePath(context.Config.ProjectRoot, path).Replace('\\', '/');

    /// <summary>
    /// The configuration annotation files are compiled with. They run inside of the compiler, on
    /// Lua 5.4 whatever the project targets, and count from 1 like the tables they receive.
    /// </summary>
    private static Config EnvironmentOf(Config project, Config author)
    {
        var config = project.Clone();
        config.AnnotationFile = true;
        config.ReplMode = false;
        config.Minify = false;
        config.Target = LuaVersion.Lua54;
        config.Reflection = new ReflectionSection { Mode = ReflectionMode.None };
        config.Rules = author.Rules;
        config.Code = new CodeSection
        {
            IndexBase = 1,
            ConcatOperator = author.Code.ConcatOperator,
            StringInterpolation = author.Code.StringInterpolation,
            AltBooleanOperators = author.Code.AltBooleanOperators,
            Semicolons = author.Code.Semicolons,
            StripUnused = author.Code.StripUnused,
            Libs = [..author.Code.Libs],
        };
        return config;
    }

    private static AnnotationLoad Compile(string path, string source, Config config)
    {
        var compiler = new NebraCompiler { Config = config };
        compiler.AddSource(path, source);

        var manager = new PassManager();
        manager.BuildOrder(PassManager.AnnotationFilePipeline);
        var isCompiled = !compiler.HasSyntaxErrors && manager.Run(compiler.Diagnostics, compiler.AllPackages, compiler.TypeUniverse, compiler.SymAlloc,
            compiler.ScopeAlloc, compiler.NodeAlloc, compiler.Names, compiler.Cache, compiler.Config);

        var files = compiler.AllPackages.SelectMany(package => package.Files).Distinct().Where(file => file is { Filename: not null, IsDeclarationFile: false }).ToList();
        var dependencies = files.Where(file => file.Filename != path && File.Exists(file.Filename)).ToDictionary(file => file.Filename!, file => file.Content);
        var file = files.FirstOrDefault(candidate => candidate.Filename == path);
        var isUsable = isCompiled && !compiler.Diagnostics.HasErrors && file?.GeneratedLua != null;
        return new AnnotationLoad(isUsable ? Define(path, file!, files, ContextOf(compiler)) : null, compiler.Diagnostics.Diagnostics, dependencies);
    }

    private static PassContext ContextOf(NebraCompiler compiler) => new(compiler.Diagnostics, compiler.AllPackages, compiler.TypeUniverse, compiler.SymAlloc,
        compiler.ScopeAlloc, compiler.NodeAlloc, compiler.Names, compiler.Cache, compiler.Config);

    private static AnnotationDefinition Define(string path, PreparsedFile file, List<PreparsedFile> files, PassContext context)
    {
        var meta = AnnotationMeta.Read(file.Hir.Body);
        var modules = files.Where(module => module != file && module.GeneratedLua != null).Select(Module).ToList();
        var paths = modules.Select(module => module.Path).ToHashSet();
        var names = new ModuleNames(context);
        var imports = files.ToDictionary(importer => importer.Filename!, importer => ResolvedImports(context.Cache, names, importer, paths));
        return new AnnotationDefinition(Path.GetFileNameWithoutExtension(path), meta.Targets, meta.Parameters, Module(file), modules, imports);
    }

    private static AnnotationModule Module(PreparsedFile file) => new(file.Filename!, file.GeneratedLua!, file.GeneratedLineSources ?? []);

    /// <summary>
    /// The file behind each path the Lua of <paramref name="importer"/> loads a module by, limited
    /// to the modules that were compiled to Lua.
    /// </summary>
    private static IReadOnlyDictionary<string, string> ResolvedImports(Dictionary<string, object> cache, ModuleNames names, PreparsedFile importer, HashSet<string> modules)
    {
        var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var import in importer.Hir.Imports)
        {
            if (!cache.TryGetValue(ImportGraph.ResolutionKey(importer, import), out var entry)) continue;
            if (entry is not ResolvedModule { File.Filename: { } target } module || !modules.Contains(target)) continue;
            resolved[names.PathOf(import, module, importer.Filename!)] = target;
        }

        return resolved;
    }
}
