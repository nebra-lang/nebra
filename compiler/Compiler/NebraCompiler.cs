using Nebra.Compiler.Passes;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.Doc;
using Nebra.IR;
using Nebra.Syntax;

namespace Nebra.Compiler;

/// <summary>
/// The nebra compiler is the main class that orchestrates the compilation process. It takes care of parsing the source
/// code, performing various compilation passes, and generating the final output. It also manages the overall state of
/// the compilation process, such as the symbol table, the name map, the IR modules, etc. The nebra compiler is
/// designed to be modular and extensible, allowing for easy addition of new features and optimizations in the future.
/// </summary>
public class NebraCompiler
{
    /// <summary>
    /// The diagnostics bag is a collection of diagnostics that are generated during the compilation process.
    /// </summary>
    public DiagnosticsBag Diagnostics { get; } = new();
    
    /// <summary>
    /// A dictionary that maps package paths to their corresponding package contexts.
    /// </summary>
    public Dictionary<string, PackageContext> Packages { get; } = new();
    
    /// <summary>
    /// The NodeID allocator for this compiler run.
    /// </summary>
    public IDAlloc<NodeID> NodeAlloc { get; } = new();
    
    /// <summary>
    /// The SymID allocator for this compiler run.
    /// </summary>
    public IDAlloc<SymID> SymAlloc { get; } = new();
    
    /// <summary>
    /// The ScopeID allocator for this compiler run.
    /// </summary>
    public IDAlloc<ScopeID> ScopeAlloc { get; } = new();
    
    /// <summary>
    /// The global type table that holds all the types that are defined in the whole project.
    /// </summary>
    public TypeTable TypeUniverse { get; } = new(new IDAlloc<TypID>());

    /// <summary>
    /// The name map containing the compilers mangle and original names for all symbols in the whole project.
    /// </summary>
    public NameMap Names { get; } = new();

    /// <summary>
    /// The package the declaration libraries are loaded into, once for the whole build. Every
    /// package added with <see cref="AddSource(string, string)"/> looks up what it does not
    /// declare itself here.
    /// </summary>
    public PackageContext Library { get; }

    /// <summary>The packages a build runs over: <see cref="Library"/> first, then every source package.</summary>
    public List<PackageContext> AllPackages => [Library, ..Packages.Values];

    public NebraCompiler()
    {
        var scopes = new ScopeGraph(Diagnostics, ScopeAlloc);
        Library = new PackageContext("<libraries>", new SymbolArena(SymAlloc), scopes, TypeUniverse, scopes.Root)
        {
            IsLibrary = true
        };
    }

    /// <summary>
    /// The configuration for the compiler. This controls language-level behavior such as the concat operator,
    /// index base, string interpolation, etc.
    /// </summary>
    public Config Config { get; set; } = new();

    /// <summary>Called after each pass of <see cref="Compile"/> or <see cref="Check"/> with its name and duration.</summary>
    public Action<string, TimeSpan>? PassCompleted { get; set; }

    /// <summary>Called before each pass with its name, its position in the run and the number of passes.</summary>
    public Action<string, int, int>? PassStarting { get; set; }

    /// <summary>Stops <see cref="Compile"/> or <see cref="Check"/> between two passes once cancelled.</summary>
    public CancellationToken CancellationToken { get; set; }
    
    /// <summary>
    /// Adds a source file to the compiler. The source file is preparsed and converted into the high-level intermediate
    /// representation (HIR) before being added to the compiler's internal state. If the preparsing process fails, an
    /// error diagnostic is reported and the source file is not added to the compiler.
    /// </summary>
    /// <param name="source">The source code content of the source file.</param>
    public void AddRawSource(string source) => AddSource("", source);
    
    /// <summary>
    /// Adds a source file to the compiler. The source file is preparsed and converted into the high-level intermediate
    /// representation (HIR) before being added to the compiler's internal state. If the preparsing process fails, an
    /// error diagnostic is reported and the source file is not added to the compiler.
    /// </summary>
    /// <param name="file">The filename (full path) of the source file.</param>
    public void AddSource(string file) => AddSource(file, File.ReadAllText(file));

    /// <summary>
    /// Adds a source file to the compiler. The source file is preparsed and converted into the high-level intermediate
    /// representation (HIR) before being added to the compiler's internal state. If the preparsing process fails, an
    /// error diagnostic is reported and the source file is not added to the compiler.
    /// </summary>
    /// <param name="filename">The filename (full path) of the source file.</param>
    /// <param name="source">The source code content of the source file.</param>
    public void AddSource(string filename, string source)
    {
        var file = new PreparsedFile(filename, source);
        if (!DeepStack.Run(() => Preparse(file)))
        {
            return;
        }
        
        if (Packages.TryGetValue(file.Filename ?? string.Empty, out var pkg))
        {
            pkg.Files.Add(file);
        }
        else
        {
            var sc = new ScopeGraph(Diagnostics, ScopeAlloc, Library.Scopes);
            var newPkg = new PackageContext(filename, new SymbolArena(SymAlloc, Library.Syms), sc, TypeUniverse, sc.Root);
            newPkg.Files.Add(file);
            Packages[file.Filename ?? string.Empty] = newPkg;
        }
    }

    /// <summary>Values the passes of one run share with each other and with the caller, by key.</summary>
    public Dictionary<string, object> Cache { get; } = new();

    /// <summary>Whether a source file has a syntax error, so that its program is known only in part.</summary>
    public bool HasSyntaxErrors { get; private set; }

    /// <summary>
    /// Runs the analysis passes only - binding, name and type resolution and every check - without
    /// generating code. For callers that want the diagnostics and the typed program, not the output.
    /// </summary>
    public bool Check() => Run(PassManager.CheckPipeline);

    /// <summary>
    /// Compiles the added source files into the final output. A syntax error ends the compilation
    /// before the passes: what they would find in a program known only in part are consequences of it.
    /// </summary>
    /// <returns>true if the compilation was successful, false otherwise.</returns>
    public bool Compile() => !HasSyntaxErrors && Run(PassManager.CompilerPipeline);

    private bool Run(string[] pipeline)
    {
        var manager = new PassManager
        {
            PassCompleted = PassCompleted,
            PassStarting = PassStarting,
            CancellationToken = CancellationToken
        };
        manager.BuildOrder(pipeline);

        return DeepStack.Run(() => manager.Run(Diagnostics, AllPackages, TypeUniverse, SymAlloc, ScopeAlloc, NodeAlloc,
            Names, Cache, Config));
    }

    /// <summary>
    /// Prepares the source code and converts it into the high-level intermediate representation (HIR).
    /// </summary>
    /// <param name="file">The preparsed file containing the source code and its associated metadata.</param>
    /// <returns>true if the preparsing was successful, false otherwise.</returns>
    private bool Preparse(PreparsedFile file)
    {
        var hasErrors = false;
        try
        {
            var visitor = new IRVisitor(file.Filename, NodeAlloc, Diagnostics, Config);
            var script = (IRScript)visitor.Visit(ParseReportingErrors(file, out hasErrors));
            HasSyntaxErrors |= hasErrors || visitor.HasSyntaxErrors;
            DocBinder.Bind(script, file.Content);
            file.Hir = script;
            return true;
        }
        catch (NestingException exception)
        {
            var span = exception.Span;
            Diagnostics.Report(new TextSpan(file.Filename, span.StartLn, span.StartCol, span.EndLn, span.EndCol), DiagnosticCode.ErrNestedTooDeeply);
        }
        catch (Exception)
        {
            if (!hasErrors) Diagnostics.Report(new TextSpan(file.Filename, 1, 1, 1, 1), DiagnosticCode.ErrPreparsingFailed);
        }

        HasSyntaxErrors = true;
        return false;
    }

    /// <summary>
    /// Parses <paramref name="file"/> with its syntax errors reported, or reuses the tree of an
    /// identical text that parsed cleanly before, which has no errors to report.
    /// </summary>
    private NebraParser.ScriptContext ParseReportingErrors(PreparsedFile file, out bool hasErrors)
    {
        hasErrors = false;
        if (ParseTreeCache.TryGetClean(file.Content, out var cached)) return cached;

        var errors = new SyntaxErrorListener(Diagnostics, file.Filename);
        var tree = SourceParser.Create(file.Content, errors).script();
        hasErrors = errors.Count > 0;
        ParseTreeCache.Add(file.Content, tree, hasErrors);
        return tree;
    }
}
