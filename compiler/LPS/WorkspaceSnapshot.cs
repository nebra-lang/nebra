using Nebra.Compiler.Annotations;
using System.Collections.Concurrent;
using Nebra.Compiler;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol;

namespace Nebra.LPS;

/// <summary>A source file handed to a snapshot: where it lives and the text to compile for it.</summary>
public sealed record SourceDocument(string Path, string Text, string? Uri = null);

/// <summary>
/// The workspace compiled once, as a whole. Every source file goes through the same passes as
/// <c>nebra build</c>, with open documents contributing their editor content, so the editor and
/// the build agree. All files share one type table and one symbol ID space: a symbol or type
/// reached through one file is the same object everywhere. A snapshot never changes once built;
/// an edit leads to the next one.
/// </summary>
public sealed class WorkspaceSnapshot
{
    private static readonly StringComparer PathComparer = Nebra.Compiler.SourcePaths.Comparer;

    private readonly Dictionary<string, SourceDocument> _documents;
    private readonly Dictionary<string, (PackageContext Package, PreparsedFile File)> _files;
    private readonly Dictionary<NodeID, Node> _nodes;
    private readonly Dictionary<NodeID, string> _nodeFiles;
    private readonly Dictionary<SymID, (PackageContext Package, Symbol Symbol)> _symbols;
    private readonly Dictionary<string, List<Diagnostic>> _diagnostics;
    private readonly HashSet<string> _staleFiles;
    private readonly ConcurrentDictionary<string, AnalysisResult?> _results = new(PathComparer);
    private NameResolver? _names;
    private OccurrenceIndex? _occurrences;
    private Tuple<HashSet<string>, bool>? _behindSyntaxErrors;

    /// <summary>The workspace version this snapshot was built for.</summary>
    public long Version { get; }

    /// <summary>The exception a pass threw while building, if any; the snapshot then holds what was produced before it.</summary>
    public Exception? Failure { get; }

    /// <summary>
    /// Whether this snapshot covers the whole workspace. A snapshot of a single document holds that
    /// document and what it imports, which answers questions about positions in it but not about
    /// who else uses a symbol.
    /// </summary>
    public bool IsWorkspace { get; private init; }

    /// <summary>How long each phase of building this snapshot took, in order: parsing, every pass, indexing.</summary>
    public IReadOnlyList<(string Phase, TimeSpan Duration)> Timings { get; private init; } = [];

    /// <summary>The configuration this snapshot was compiled with.</summary>
    public Config Config { get; private init; } = null!;

    /// <summary>The type table every file of this snapshot shares.</summary>
    public TypeTable Types { get; private init; } = null!;

    /// <summary>The paths of the source files compiled into this snapshot.</summary>
    public IEnumerable<string> SourcePaths => _documents.Keys;

    private WorkspaceSnapshot(long version, Exception? failure, Dictionary<string, SourceDocument> documents,
        Dictionary<string, (PackageContext Package, PreparsedFile File)> files, Dictionary<NodeID, Node> nodes,
        Dictionary<NodeID, string> nodeFiles, Dictionary<SymID, (PackageContext Package, Symbol Symbol)> symbols,
        Dictionary<string, List<Diagnostic>> diagnostics, HashSet<string> staleFiles)
    {
        Version = version;
        Failure = failure;
        _documents = documents;
        _files = files;
        _nodes = nodes;
        _nodeFiles = nodeFiles;
        _symbols = symbols;
        _diagnostics = diagnostics;
        _staleFiles = staleFiles;
    }

    /// <summary>
    /// Compiles <paramref name="documents"/> with <paramref name="config"/>. A document whose text
    /// does not parse into a program is compiled from <paramref name="lastParsed"/> instead when
    /// that holds a version of it, so its importers keep resolving while it is being edited; only
    /// its syntax errors are reported then. When the compiler itself fails, every document that
    /// changed since is compiled from there, and the failure is reported in it. Cancelling
    /// <paramref name="cancellationToken"/> stops the build between two passes with an
    /// <see cref="OperationCanceledException"/>.
    /// </summary>
    public static WorkspaceSnapshot Build(long version, Config config, IReadOnlyCollection<SourceDocument> documents,
        IReadOnlyDictionary<string, string> lastParsed, bool isWorkspace = true,
        CancellationToken cancellationToken = default, Action<string, int, int>? passStarting = null)
    {
        return DeepStack.Run(() =>
        {
            var snapshot = Compile(version, config, documents, lastParsed, isWorkspace, null, cancellationToken, passStarting);
            return snapshot.Failure != null && documents.Any(document => HasChanged(document, lastParsed))
                ? Compile(version, config, documents, lastParsed, isWorkspace, snapshot.Failure, cancellationToken, passStarting)
                : snapshot;
        });
    }

    private static bool HasChanged(SourceDocument document, IReadOnlyDictionary<string, string> lastParsed)
    {
        return lastParsed.TryGetValue(Path.GetFullPath(document.Path), out var previous) && previous != document.Text;
    }

    /// <summary>
    /// Compiles the documents once. After <paramref name="failed"/>, the exception the compiler
    /// threw for them, those that changed are compiled from <paramref name="lastParsed"/>.
    /// </summary>
    private static WorkspaceSnapshot Compile(long version, Config config, IReadOnlyCollection<SourceDocument> documents,
        IReadOnlyDictionary<string, string> lastParsed, bool isWorkspace, Exception? failed,
        CancellationToken cancellationToken, Action<string, int, int>? passStarting)
    {
        var timings = new List<(string, TimeSpan)>();
        var compiler = new NebraCompiler
        {
            Config = config,
            PassCompleted = (pass, duration) => timings.Add((pass, duration)),
            PassStarting = passStarting,
            CancellationToken = cancellationToken
        };
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var staleFiles = new HashSet<string>(PathComparer);
        var byPath = new Dictionary<string, SourceDocument>(PathComparer);

        foreach (var document in documents)
        {
            var path = Path.GetFullPath(document.Path);
            byPath[path] = document with { Path = path };
            if (failed != null && HasChanged(document, lastParsed))
            {
                compiler.Diagnostics.Report(new TextSpan(path, 1, 1, 1, 1), DiagnosticCode.ErrCompilerFailed, failed.Message);
                compiler.AddSource(path, lastParsed[path]);
                staleFiles.Add(path);
                continue;
            }

            compiler.AddSource(path, document.Text);

            if (compiler.Packages.ContainsKey(path) || !lastParsed.TryGetValue(path, out var previous))
            {
                continue;
            }

            compiler.AddSource(path, previous);
            if (compiler.Packages.ContainsKey(path))
            {
                staleFiles.Add(path);
            }
        }

        timings.Add(("Parse", System.Diagnostics.Stopwatch.GetElapsedTime(started)));

        var failure = failed;
        try
        {
            compiler.Check();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            failure = exception;
        }

        started = System.Diagnostics.Stopwatch.GetTimestamp();
        var files = CollectFiles(compiler);
        var (nodes, nodeFiles) = IndexNodes(files.Values.Select(entry => entry.File));
        var builtinPrograms = compiler.Library.Files.Where(file => !Path.IsPathRooted(file.Filename)).Select(file => file.Hir).ToList();
        var builtins = builtinPrograms
            .SelectMany(NodeFinder.BuildNodeRegistry)
            .ToDictionary(entry => entry.Key, entry => entry.Value);
        var symbols = IndexSymbols(compiler);
        var diagnostics = GroupDiagnostics(compiler.Diagnostics, staleFiles);

        timings.Add(("Index", System.Diagnostics.Stopwatch.GetElapsedTime(started)));

        return new WorkspaceSnapshot(version, failure, byPath, files, nodes, nodeFiles, symbols, diagnostics, staleFiles)
        {
            Timings = timings,
            BuiltinDeclarations = builtins,
            BuiltinPrograms = builtinPrograms,
            Annotations = compiler.Cache.TryGetValue(AnnotationRegistry.CacheKey, out var registry) && registry is AnnotationRegistry annotations
                ? annotations
                : new AnnotationRegistry(),
            Reflection = compiler.Cache.TryGetValue(ReflectionRegistry.CacheKey, out var reflection) && reflection is ReflectionRegistry reflected
                ? reflected
                : new ReflectionRegistry([]),
            Expansions = compiler.Cache.TryGetValue(AnnotationExpansion.CacheKey, out var recorded) && recorded is List<AnnotationExpansion> expansions
                ? expansions
                : [],
            IsWorkspace = isWorkspace,
            Types = compiler.TypeUniverse,
            Config = config,
            Imports = ImportGraph.In(compiler.Cache)?.Imports.DistinctBy(import => import.Import.ID).ToDictionary(import => import.Import.ID) ?? []
        };
    }

    /// <summary>What every name of this snapshot stands for.</summary>
    public NameResolver Names => LazyInitializer.EnsureInitialized(ref _names, () => new NameResolver(this))!;

    /// <summary>Every place a name is written at in the project's files, grouped by what it stands for.</summary>
    public OccurrenceIndex Occurrences => LazyInitializer.EnsureInitialized(ref _occurrences, () => new OccurrenceIndex(this))!;

    /// <summary>Every symbol of the compilation, those of libraries included.</summary>
    public IEnumerable<Symbol> Symbols => _symbols.Values.Select(entry => entry.Symbol);

    /// <summary>Every node of the compilation, those of built-in libraries included.</summary>
    public IEnumerable<Node> Nodes => _nodes.Values.Concat(BuiltinDeclarations.Values);

    /// <summary>The module <paramref name="import"/> names, or null when it did not resolve.</summary>
    public ResolvedImport? Resolved(ImportStmt import) => Imports.GetValueOrDefault(import.ID);

    /// <summary>The package <paramref name="file"/> was compiled in, or null when it has no path of its own.</summary>
    public PackageContext? PackageOf(PreparsedFile file)
    {
        return !string.IsNullOrEmpty(file.Filename) && _files.TryGetValue(Path.GetFullPath(file.Filename), out var entry) ? entry.Package : null;
    }

    /// <summary>
    /// Whether <paramref name="path"/> belongs to the project itself: not to an installed package,
    /// to a project of its own further down, or to the compiler.
    /// </summary>
    public bool IsProjectFile(string? path)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path)) return false;

        var full = Path.GetFullPath(path);
        if (_documents.ContainsKey(full)) return true;

        var root = Path.GetFullPath(Config.ProjectRoot).TrimEnd(Path.DirectorySeparatorChar);
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, Nebra.Compiler.SourcePaths.Comparison)) return false;

        for (var directory = Path.GetDirectoryName(full); directory != null && !PathComparer.Equals(directory, root); directory = Path.GetDirectoryName(directory))
        {
            if (Path.GetFileName(directory) == ProjectFiles.ModulesDirectory || File.Exists(Path.Combine(directory, ProjectDirectory.ConfigFileName))) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether <paramref name="declaration"/> is written outside the project, in an installed
    /// package or a library of the compiler. A file of a package stays outside when it is open.
    /// </summary>
    public bool IsOutside(NameRef declaration) =>
        !IsProjectFile(declaration.Span.File) || Compiler.SourcePaths.IsInstalled(Path.GetRelativePath(Config.ProjectRoot, declaration.Span.File!));

    /// <summary>The place of <paramref name="span"/> for a message, such as <c>src/main.neb:12</c>.</summary>
    public string Describe(TextSpan span)
    {
        if (string.IsNullOrEmpty(span.File)) return $"line {span.StartLn}";
        var path = Path.GetRelativePath(Config.ProjectRoot, span.File).Replace(Path.DirectorySeparatorChar, '/');
        return $"{path}:{span.StartLn}";
    }

    /// <summary>The source files compiled into this snapshot with the texts they were compiled from.</summary>
    public IReadOnlyCollection<SourceDocument> Documents => _documents.Values;

    /// <summary>The views of the project's own files: its sources and the declaration files compiled with them.</summary>
    public IEnumerable<AnalysisResult> ProjectResults()
    {
        return _files.Keys.Where(IsProjectFile).Select(GetResult).OfType<AnalysisResult>();
    }

    /// <summary>The views of every file compiled from a path of its own: those of the project and those of its packages.</summary>
    public IEnumerable<AnalysisResult> CompiledResults() => _files.Keys.Select(GetResult).OfType<AnalysisResult>();

    /// <summary>The programs compiled along with the project: its packages and the built-in libraries.</summary>
    public IEnumerable<IRScript> LibraryPrograms()
    {
        return _files.Where(entry => !IsProjectFile(entry.Key)).Select(entry => entry.Value.File.Hir).Concat(BuiltinPrograms);
    }

    /// <summary>
    /// The diagnostics reported for <paramref name="path"/>. For a file compiled from its last
    /// parsable version, only the syntax errors of the current text are included.
    /// </summary>
    public IReadOnlyList<Diagnostic> DiagnosticsFor(string path)
    {
        return _diagnostics.TryGetValue(Path.GetFullPath(path), out var list) ? list : [];
    }

    /// <summary>
    /// Whether messages about <paramref name="path"/> may follow from a syntax error alone: one in the file, in a module
    /// it imports, directly or through others, or in a declaration file every file sees.
    /// </summary>
    public bool IsBehindSyntaxError(string path)
    {
        var (files, isEverywhere) = LazyInitializer.EnsureInitialized(ref _behindSyntaxErrors, () => new(FilesBehindSyntaxErrors(out var reachesAll), reachesAll))!;
        return isEverywhere || files.Contains(Path.GetFullPath(path));
    }

    private HashSet<string> FilesBehindSyntaxErrors(out bool reachesAll)
    {
        var broken = _diagnostics
            .Where(entry => entry.Value.Any(IsSyntaxError) && !_staleFiles.Contains(entry.Key) && !Compiler.SourcePaths.IsInstalled(entry.Key))
            .Select(entry => entry.Key).ToList();
        var importers = Imports.Values.Where(import => import.File.Filename != null && import.Module.File?.Filename != null)
            .ToLookup(import => Path.GetFullPath(import.Module.File!.Filename!), import => Path.GetFullPath(import.File.Filename!), PathComparer);
        reachesAll = broken.Any(path => PreparsedFile.IsDeclarationPath(path) && !importers.Contains(path));

        var reached = new HashSet<string>(broken, PathComparer);
        var open = new Queue<string>(broken);
        while (open.TryDequeue(out var path))
        {
            foreach (var importer in importers[path].Where(reached.Add)) open.Enqueue(importer);
        }

        return reached;
    }

    /// <summary>Whether <paramref name="path"/> was compiled from its last parsable version rather than its current text.</summary>
    public bool IsStale(string path) => _staleFiles.Contains(Path.GetFullPath(path));

    /// <summary>The files compiled from their last parsable version, with that version.</summary>
    public IEnumerable<(string Path, string Text)> ParsedInstead =>
        _staleFiles.Where(_files.ContainsKey).Select(path => (path, _files[path].File.Content));

    /// <summary>
    /// The view of <paramref name="path"/> in this snapshot, or null when the file is not part of
    /// the compilation. Covers source files as well as declaration files the compiler loaded.
    /// </summary>
    public AnalysisResult? GetResult(string path)
    {
        return _results.GetOrAdd(Path.GetFullPath(path), CreateResult);
    }

    /// <summary>The views of every source file compiled into this snapshot.</summary>
    public IEnumerable<AnalysisResult> SourceResults()
    {
        foreach (var path in _documents.Keys)
        {
            var result = GetResult(path);
            if (result != null)
            {
                yield return result;
            }
        }
    }

    /// <summary>Finds a symbol by ID in whichever package declared it.</summary>
    public bool TryGetSymbol(SymID id, out Symbol symbol)
    {
        if (_symbols.TryGetValue(id, out var entry))
        {
            symbol = entry.Symbol;
            return true;
        }

        symbol = null!;
        return false;
    }

    /// <summary>The path of the file declaring the symbol <paramref name="id"/>, or null for one of a built-in library.</summary>
    public string? FileDeclaring(SymID id)
    {
        return TryGetSymbol(id, out var symbol) ? _nodeFiles.GetValueOrDefault(symbol.DeclaringNode) : null;
    }

    /// <summary>Finds a node by ID together with the file it was parsed from.</summary>
    public bool TryGetNode(NodeID id, out Node node, out string file)
    {
        if (_nodes.TryGetValue(id, out node!) && _nodeFiles.TryGetValue(id, out file!))
        {
            return true;
        }

        node = null!;
        file = null!;
        return false;
    }

    /// <summary>
    /// Finds a declaration by ID, including those of built-in libraries that have no file to
    /// navigate to; for reading what a declaration says, such as its documentation.
    /// </summary>
    public bool TryGetDeclaration(NodeID id, out Node node)
    {
        return _nodes.TryGetValue(id, out node!) || BuiltinDeclarations.TryGetValue(id, out node!);
    }

    /// <summary>The annotations the build knew: the project's own and those of its dependencies.</summary>
    public AnnotationRegistry Annotations { get; private init; } = new();

    /// <summary>The declarations the build describes to runtime reflection, by id.</summary>
    public ReflectionRegistry Reflection { get; private init; } = new([]);

    /// <summary>What every annotation applied in the build expanded to.</summary>
    public IReadOnlyList<AnnotationExpansion> Expansions { get; private init; } = [];

    /// <summary>The modules imports resolved to, by the key the compiler caches them under.</summary>
    private Dictionary<NodeID, ResolvedImport> Imports { get; init; } = [];

    /// <summary>The declarations of built-in libraries, which have no file and so no place in the node index.</summary>
    private IReadOnlyDictionary<NodeID, Node> BuiltinDeclarations { get; init; } = new Dictionary<NodeID, Node>();

    private IReadOnlyList<IRScript> BuiltinPrograms { get; init; } = [];

    /// <summary>
    /// Returns the symbol <paramref name="id"/> ultimately stands for: the exported symbol it was
    /// imported from, or itself when it was not imported.
    /// </summary>
    public SymID Origin(SymID id)
    {
        return TryGetSymbol(id, out var symbol) && symbol.ImportedFrom != SymID.Invalid ? symbol.ImportedFrom : id;
    }

    private AnalysisResult? CreateResult(string path)
    {
        if (!_files.TryGetValue(path, out var entry))
        {
            return null;
        }

        _documents.TryGetValue(path, out var document);

        return new AnalysisResult
        {
            Uri = document?.Uri ?? DocumentUri.FromFileSystemPath(path).ToString(),
            FilePath = path,
            SourceText = document?.Text ?? entry.File.Content,
            File = entry.File,
            Package = entry.Package,
            Diagnostics = DiagnosticsFor(path),
            NodeRegistry = _nodes,
            FileMap = _nodeFiles,
            ImportedDeclarations = CollectImportedDeclarations(entry.Package),
            Snapshot = this
        };
    }

    private Dictionary<SymID, ImportedDecl> CollectImportedDeclarations(PackageContext package)
    {
        var imported = new Dictionary<SymID, ImportedDecl>();

        foreach (var (id, symbol) in package.Syms.ByID)
        {
            if (symbol.ImportedFrom == SymID.Invalid)
            {
                continue;
            }

            if (!_symbols.TryGetValue(symbol.ImportedFrom, out var origin))
            {
                continue;
            }

            var declaringNode = origin.Symbol.DeclaringNode;
            if (!_nodes.TryGetValue(declaringNode, out var node) || !_nodeFiles.TryGetValue(declaringNode, out var file))
            {
                continue;
            }

            imported[id] = new ImportedDecl(file, node.Span, node);
        }

        return imported;
    }

    /// <summary>
    /// Maps every file in the compilation to the package it was compiled in. A source file is
    /// keyed to its own package; a library file to the shared library package, or to the first
    /// package holding a copy of it when it could not be shared.
    /// </summary>
    private static Dictionary<string, (PackageContext Package, PreparsedFile File)> CollectFiles(NebraCompiler compiler)
    {
        var files = new Dictionary<string, (PackageContext Package, PreparsedFile File)>(PathComparer);

        foreach (var package in compiler.Packages.Values)
        {
            var own = package.Files.FirstOrDefault(file => PathComparer.Equals(file.Filename, package.Path));
            if (own != null)
            {
                files[Path.GetFullPath(package.Path)] = (package, own);
            }
        }

        foreach (var package in compiler.AllPackages)
        {
            foreach (var file in package.Files)
            {
                if (string.IsNullOrEmpty(file.Filename) || !Path.IsPathRooted(file.Filename))
                {
                    continue;
                }

                files.TryAdd(Path.GetFullPath(file.Filename), (package, file));
            }
        }

        return files;
    }

    private static (Dictionary<NodeID, Node>, Dictionary<NodeID, string>) IndexNodes(IEnumerable<PreparsedFile> files)
    {
        var nodes = new Dictionary<NodeID, Node>();
        var nodeFiles = new Dictionary<NodeID, string>();

        foreach (var file in files.Distinct())
        {
            var path = Path.GetFullPath(file.Filename!);
            foreach (var (id, node) in NodeFinder.BuildNodeRegistry(file.Hir))
            {
                nodes.TryAdd(id, node);
                nodeFiles.TryAdd(id, path);
            }
        }

        return (nodes, nodeFiles);
    }

    private static Dictionary<SymID, (PackageContext Package, Symbol Symbol)> IndexSymbols(NebraCompiler compiler)
    {
        var symbols = new Dictionary<SymID, (PackageContext Package, Symbol Symbol)>();

        foreach (var package in compiler.AllPackages)
        {
            foreach (var (id, symbol) in package.Syms.ByID)
            {
                symbols.TryAdd(id, (package, symbol));
            }
        }

        return symbols;
    }

    internal static bool IsSyntaxError(Diagnostic diagnostic) => diagnostic is { Category: DiagnosticCategory.Syntax, Level: DiagnosticLevel.Error };

    /// <summary>
    /// The diagnostics of each file. In a line that cannot be read, only the syntax error is one: the
    /// names and values the others are about are what the parser made of it.
    /// </summary>
    private static Dictionary<string, List<Diagnostic>> GroupDiagnostics(DiagnosticsBag bag, HashSet<string> staleFiles)
    {
        var grouped = new Dictionary<string, List<Diagnostic>>(PathComparer);
        var diagnostics = bag.Diagnostics;
        var unreadable = diagnostics.Where(IsSyntaxError).Select(error => (error.Span.File, error.Span.StartLn)).ToHashSet();

        foreach (var diagnostic in diagnostics)
        {
            var file = diagnostic.Span.File;
            if (string.IsNullOrEmpty(file) || !Path.IsPathRooted(file))
            {
                continue;
            }

            if (!IsSyntaxError(diagnostic) && unreadable.Contains((file, diagnostic.Span.StartLn)))
            {
                continue;
            }

            var path = Path.GetFullPath(file);
            if (staleFiles.Contains(path) && diagnostic.Category != DiagnosticCategory.Syntax && diagnostic.Code != DiagnosticCode.ErrCompilerFailed)
            {
                continue;
            }

            if (!grouped.TryGetValue(path, out var list))
            {
                list = [];
                grouped[path] = list;
            }

            if (!list.Any(existing => SameDiagnostic(existing, diagnostic)))
            {
                list.Add(diagnostic);
            }
        }

        return grouped;
    }

    private static bool SameDiagnostic(Diagnostic left, Diagnostic right)
    {
        return left.Code == right.Code
            && left.Message == right.Message
            && left.Span.StartLn == right.Span.StartLn
            && left.Span.StartCol == right.Span.StartCol;
    }
}
