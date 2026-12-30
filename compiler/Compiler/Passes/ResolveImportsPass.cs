using Nebra.Compiler.Declarations;
using Nebra.Configuration;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed class ResolveImportsPass() : Pass(PassName, PassScope.PerBuild)
{
    public const string PassName = "ResolveImports";

    private ModuleResolver? _resolver;

    public override bool Run(PassContext context)
    {
        _resolver = ModuleResolver.Of(context);

        var newFiles = new List<PreparsedFile>();

        var preexisting = new HashSet<PreparsedFile>();
        foreach (var pkg in context.Pkgs)
            foreach (var f in pkg.Files) preexisting.Add(f);

        // Resolving an import injects the imported file into the package, and that
        // file has imports of its own - a dependency's modules import each other.
        // Walking a single snapshot would leave those unresolved, so keep going
        // until a round finds nothing new to process.
        var processed = new HashSet<PreparsedFile>();
        bool progressed;
        do
        {
            progressed = false;
            foreach (var pkg in context.Pkgs)
            {
                foreach (var file in pkg.Files.ToList())
                {
                    if (!processed.Add(file)) continue;
                    ProcessFileImports(context, pkg, file, newFiles);
                    progressed = true;
                }
            }
        } while (progressed);

        var freshlyInjected = newFiles.Where(f => !preexisting.Contains(f)).ToList();
        if (freshlyInjected.Count > 0)
            BindAndResolveNewFiles(context, freshlyInjected);

        OutputLayout.Of(context).Include(newFiles.Where(file => !file.IsDeclarationFile).Select(file => file.Filename!));
        ReportImportCycles(context);
        SortFilesByImportOrder(context);
        LinkAllImportedOverloads(context);

        return true;
    }

    /// <summary>
    /// Binds every overload behind each named import before names are resolved, so a call through
    /// the import sees all of them as candidates.
    /// </summary>
    private static void LinkAllImportedOverloads(PassContext context)
    {
        foreach (var import in ImportGraph.Of(context).Imports.Where(import => import.Import.Kind == ImportKind.Named))
        {
            if (ExportsOf(import) is not { } exports) continue;

            foreach (var specifier in import.Import.Specifiers)
            {
                if (exports.Symbols.TryGetValue(specifier.Name.Name, out var exported))
                    LinkImportedOverloads(context, import, exports, exported, specifier.Alias ?? specifier.Name);
            }
        }
    }

    /// <summary>
    /// Reorders each package's files so that a file always follows the ones it imports.
    /// </summary>
    /// <remarks>
    /// Every pass after this one walks the files in order and resolves each in turn, so a class
    /// used across a module boundary is only complete once its defining file has been through
    /// them. Discovery order does not respect that: the project scan is filesystem order, and a
    /// dependency's modules are appended as imports pull them in. Sorting here makes the result
    /// independent of both. <see cref="ReportImportCycles"/> has already rejected cycles, so a
    /// topological order exists; files that import nothing keep their original relative order.
    /// </remarks>
    private static void SortFilesByImportOrder(PassContext context)
    {
        foreach (var pkg in context.Pkgs)
        {
            var byPath = new Dictionary<string, PreparsedFile>(SourcePaths.Comparer);
            foreach (var file in pkg.Files)
            {
                if (string.IsNullOrEmpty(file.Filename)) continue;
                byPath.TryAdd(Path.GetFullPath(file.Filename), file);
            }

            var ordered = new List<PreparsedFile>(pkg.Files.Count);
            var state = new Dictionary<PreparsedFile, int>();

            foreach (var file in pkg.Files.ToList())
                VisitForOrder(context, pkg, file, byPath, state, ordered);

            var placed = new HashSet<PreparsedFile>(ordered);
            foreach (var file in pkg.Files)
                if (placed.Add(file)) ordered.Add(file);

            pkg.Files.Clear();
            pkg.Files.AddRange(ordered);
        }
    }

    private static void VisitForOrder(PassContext context, PackageContext pkg, PreparsedFile file,
        Dictionary<string, PreparsedFile> byPath, Dictionary<PreparsedFile, int> state,
        List<PreparsedFile> ordered)
    {
        if (state.TryGetValue(file, out var mark))
        {
            // 1 means "on the current path": a cycle, already reported. Stop rather than recurse.
            return;
        }

        state[file] = 1;

        if (file.Filename != null)
        {
            foreach (var import in file.Hir.Imports)
            {
                if (!context.Cache.TryGetValue(ImportGraph.ResolutionKey(file, import), out var obj) || obj is not ResolvedModule resolved) continue;
                if (resolved.FilePath == null) continue;
                if (!byPath.TryGetValue(Path.GetFullPath(resolved.FilePath), out var target)) continue;
                if (ReferenceEquals(target, file)) continue;

                VisitForOrder(context, pkg, target, byPath, state, ordered);
            }
        }

        state[file] = 2;
        ordered.Add(file);
    }

    /// <summary>
    /// Reports a cycle in the source-level import graph. Each module is emitted as a Lua chunk
    /// that <c>require</c>s the ones it imports, and Lua only caches a module once it has finished
    /// loading, so a cycle recurses until the C stack overflows. The failure surfaces at load time
    /// with no indication of which imports formed the loop, which is why it is rejected here. An
    /// import inside of a function runs later, when both modules are loaded, and closes no cycle.
    /// Declaration modules are left out: they carry no code to load.
    /// </summary>
    private void ReportImportCycles(PassContext context)
    {
        var edges = new Dictionary<string, List<ImportEdge>>(SourcePaths.Comparer);

        foreach (var pkg in context.Pkgs)
        {
            foreach (var file in pkg.Files)
            {
                if (file.Filename == null) continue;

                foreach (var import in file.Hir.ImportsWhenLoaded)
                {
                    if (import.IsTypeOnly || import.IsTypeImport) continue;
                    if (!context.Cache.TryGetValue(ImportGraph.ResolutionKey(file, import), out var obj) || obj is not ResolvedModule resolved) continue;
                    if (resolved.Kind != ModuleKind.NebraSource || resolved.FilePath == null) continue;

                    var from = Path.GetFullPath(file.Filename);
                    if (!edges.TryGetValue(from, out var list))
                    {
                        list = [];
                        edges[from] = list;
                    }

                    list.Add(new ImportEdge(Path.GetFullPath(resolved.FilePath), import.Module.Name, import.Module.Span));
                }
            }
        }

        var state = new Dictionary<string, int>(SourcePaths.Comparer);
        foreach (var start in edges.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            WalkForCycle(context, edges, state, start);
        }
    }

    /// <summary>
    /// Depth-first walk marking nodes 1 while they are on the stack and 2 once finished, so an
    /// edge back to a node still on the stack is the import that closes a cycle.
    /// </summary>
    private static void WalkForCycle(PassContext context, Dictionary<string, List<ImportEdge>> edges,
        Dictionary<string, int> state, string node)
    {
        if (state.TryGetValue(node, out var mark) && mark != 0) return;

        state[node] = 1;
        if (edges.TryGetValue(node, out var outgoing))
        {
            foreach (var edge in outgoing)
            {
                if (state.TryGetValue(edge.To, out var targetMark) && targetMark == 1)
                {
                    var key = $"import_cycle_reported:{edge.To}:{node}";
                    if (context.Cache.TryAdd(key, true))
                        context.Diag.Report(edge.Span, Diagnostics.DiagnosticCode.ErrTopLevelCycle, edge.ModuleName);
                    continue;
                }

                WalkForCycle(context, edges, state, edge.To);
            }
        }

        state[node] = 2;
    }

    private sealed record ImportEdge(string To, string ModuleName, Diagnostics.TextSpan Span);

    private void ProcessFileImports(PassContext ctx, PackageContext pkg, PreparsedFile file,
        List<PreparsedFile> newFiles)
    {
        GlobImports.Expand(file, _resolver!.SourceRootOf(file.Filename), ctx.Diag, ctx.NodeAlloc);

        foreach (var import in file.Hir.Imports.ToList())
        {
            var importer = import.IsAutomatic ? _resolver!.ProjectImporter : file.Filename;
            var resolved = import.Module.IsMissing ? null : _resolver!.Resolve(import.Module.Name, importer, ctx.Pkgs, ctx.Diag, ctx.NodeAlloc);

            if (resolved == null)
            {
                foreach (var specifier in import.Specifiers) MarkMissing(pkg, specifier.Alias ?? specifier.Name);
                if (import.Alias is { } alias) MarkMissing(pkg, alias);

                if (import.IsAutomatic)
                    ctx.Diag.ReportWithHelp(ConfigPlaces.Of(ctx.Config, "code", "auto_imports"), Diagnostics.DiagnosticCode.ErrModuleNotFound,
                        $"the paths in auto_imports start at the source directory '{ctx.Config.Source}'", null, import.Module.Name);
                else if (import.Module is not { IsMissing: true, Span.IsEmpty: true })
                    ctx.Diag.Report(import.Module.Span, Diagnostics.DiagnosticCode.ErrModuleNotFound, import.Module.Name);
                continue;
            }

            ctx.Cache[ImportGraph.ResolutionKey(file, import)] = resolved;

            if (resolved is { RuntimeGlobal: not null, IsPackageRoot: false } && !import.IsTypeImport && !import.IsTypeOnly)
                ctx.Diag.Report(import.Module.Span, Diagnostics.DiagnosticCode.ErrRuntimeGlobalSubpath,
                    import.Module.Name, resolved.RuntimePackage ?? "", resolved.RuntimeGlobal);

            if (!import.IsTypeImport && !import.IsTypeOnly && _resolver.MissingLuaFile(import.Module.Name, resolved, file.Filename) is { } missing)
                ctx.Diag.Report(import.Module.Span, Diagnostics.DiagnosticCode.WrnPackageModuleWithoutLua, import.Module.Name, missing);

            if (resolved is { Kind: ModuleKind.NebraSource or ModuleKind.Declaration, File: not null })
            {
                if (!newFiles.Contains(resolved.File))
                    newFiles.Add(resolved.File);
            }
        }
    }

    private static void MarkMissing(PackageContext package, NameRef name)
    {
        if (package.Syms.GetByID(name.Sym, out var symbol)) symbol.Flags |= SymbolFlags.Missing;
    }

    /// <summary>
    /// Runs <see cref="BindDeclarePass"/> on each freshly-loaded library file
    /// inside its own sub-scope of the package root. The sub-scope keeps the
    /// library's <c>export</c> names from clashing with the consumer's
    /// <c>import { … }</c> declarations (which BindDeclare put into the package
    /// root earlier in this pass cycle); <see cref="ResolveFromNebraSource"/>
    /// then walks the sub-scope to copy types onto the import bindings.
    /// </summary>
    private static void BindAndResolveNewFiles(PassContext ctx, List<PreparsedFile> newFiles)
    {
        var bindPass = new BindDeclarePass();

        foreach (var pkg in ctx.Pkgs)
        {
            foreach (var file in newFiles)
            {
                if (!pkg.Files.Contains(file)) continue;

                if (file.BindingScopeOverride == null)
                    file.BindingScopeOverride = pkg.Scopes.NewScope(pkg.Root);

                var fileCtx = new PassContext(ctx.Diag, ctx.Pkgs, pkg, file, ctx.Types,
                    ctx.SymAlloc, ctx.ScopeAlloc, ctx.NodeAlloc, ctx.Names, ctx.Cache, ctx.Config);
                bindPass.Run(fileCtx);
            }
        }
    }

    /// <summary>
    /// Copies the type of every exported symbol onto the names importing it. Invoked from
    /// <see cref="ResolveTypeRefsPass"/> once class, interface and enum types are declared, and
    /// again by <see cref="InferTypesPass"/> whenever more symbols have their type.
    /// </summary>
    public static void PropagateImportTypes(PassContext ctx) => PropagateImportTypes(ctx, ImportGraph.Of(ctx).Imports);

    /// <summary>Copies the types of what <paramref name="imports"/> name onto the names they bind.</summary>
    public static void PropagateImportTypes(PassContext ctx, IEnumerable<ResolvedImport> imports)
    {
        foreach (var import in imports)
        {
            if (ExportsOf(import) is not { } exports) continue;

            foreach (var specifier in import.Import.Specifiers)
            {
                if (!exports.Symbols.TryGetValue(specifier.Name.Name, out var exported))
                {
                    ReportMissingImportMember(ctx, import, exports, specifier);
                    continue;
                }

                var importName = specifier.Alias ?? specifier.Name;
                CopySymbolType(exports.Package, exported, import.Package, importName.Sym);
                CopyConstness(exports.Package, exported, import.Package, importName.Sym);
                LinkImportedOverloads(ctx, import, exports, exported, importName);
            }

            if (import.Import.Alias is not { } alias) continue;
            if (import.DeclaredModule is { } module) CopySymbolType(import.SourcePackage, module.ModuleName.Sym, import.Package, alias.Sym);
            TypeModuleValue(ctx, import, exports, alias);
        }
    }

    /// <summary>
    /// Types the name bound to a whole module: what the module returns, otherwise the table with
    /// everything it exports. A declaration written by hand does not tell whether its module returns a
    /// table or a single value with these members, so a default import of one knows the members and
    /// takes everything else as it comes.
    /// </summary>
    private static void TypeModuleValue(PassContext ctx, ResolvedImport import, ModuleExports exports, NameRef alias)
    {
        var file = import.Module.File!;
        if (file.HasSyntaxErrors || !import.Package.Syms.GetByID(alias.Sym, out var symbol)) return;

        var isDeclared = import.DeclaredModule != null || file.IsDeclarationFile;
        if (!isDeclared && file.Hir.Return is { } returned)
        {
            if (returned.Values is [NameExpr value])
            {
                CopySymbolType(exports.Package, value.Name.Sym, import.Package, alias.Sym);
                if (value.Name.Overloads is { Count: > 1 }) symbol.Type = value.Type;
            }
            else if (returned.Values is [var first, ..]) symbol.Type = first.Type;
            return;
        }

        if (import.DeclaredModule is { } module && ReturnedIn(exports.Package, exports.Scope, module) is { } single)
        {
            CopySymbolType(exports.Package, single, import.Package, alias.Sym);
            if (exports.Package.Syms.GetByID(single, out var described) && TypeOfExport(ctx, exports.Package, described) is FunctionType { Overloads.Count: > 0 } overloaded) symbol.Type = overloaded.ID;
            return;
        }

        var members = new Dictionary<string, Symbol>(StringComparer.Ordinal);
        var fields = new List<StructType.Field>();
        foreach (var (name, exported) in exports.Symbols)
        {
            if (!exports.Package.Syms.GetByID(exported, out var member) || (member.ImportedKind ?? member.Kind) == SymbolKind.Interface) continue;

            members[name] = member;
            fields.Add(new StructType.Field(new NameRef(name, member.Span), TypeOfExport(ctx, exports.Package, member)));
        }

        var isComplete = !isDeclared || import.Import.Kind != ImportKind.Default;
        var table = ctx.Types.DeclareType(new StructType(fields)).ID;
        symbol.Module = new ImportedModule(import.Import.Module.Name, exports, members, table, isComplete);
        if (isComplete) symbol.Type = table;
    }

    /// <summary>The symbol of the member a generated declaration describes the returned value of its module by.</summary>
    private static SymID? ReturnedIn(PackageContext package, ScopeID scope, DeclareModuleDecl module) =>
        ReturnedValue.NameIn(module) is { } name && package.Scopes.LookupInScope(scope, name) is [var symbol, ..] ? symbol : null;

    /// <summary>The type of <paramref name="exported"/> as a value, which takes the arguments of any overload where it is several functions.</summary>
    private static Type TypeOfExport(PassContext ctx, PackageContext package, Symbol exported)
    {
        var overloads = package.Scopes.LookupInScope(exported.Owner, exported.Name)
            .Select(overload => package.Syms.GetByID(overload, out var symbol) && ctx.Types.GetByID(symbol.Type, out var type) ? type : null)
            .OfType<FunctionType>().DistinctBy(function => function.ID).ToList();
        if (overloads.Count > 1) return ctx.Types.DeclareType(FunctionType.Overloaded(overloads));

        return ctx.Types.GetByID(exported.Type, out var exportedType) ? ClassReference.ValueTypeOf(ctx.Types, exported, exportedType) : ctx.Types.PrimAny;
    }

    /// <summary>What the module of <paramref name="import"/> gives to the file it is written in, or null for a module that was not bound.</summary>
    internal static ModuleExports? ExportsOf(ResolvedImport import)
    {
        return ExportsOf(import.SourcePackage, import.Module.File!, import.DeclaredModule, import.File);
    }

    /// <summary>
    /// What <paramref name="file"/> gives to <paramref name="importer"/>, or what its block
    /// <paramref name="module"/> does. Null for a module that was not bound.
    /// </summary>
    internal static ModuleExports? ExportsOf(PackageContext package, PreparsedFile file, DeclareModuleDecl? module, PreparsedFile? importer)
    {
        if (module == null)
        {
            var fileScope = file.BindingScopeOverride ?? package.Root;
            return new ModuleExports(package, fileScope, ExportedSymbols(package, fileScope, file.Hir.Body, file.IsDeclarationFile));
        }

        var isSameLibrary = importer == file;
        return package.Scopes.EnclosingScope(module.ID, out var moduleScope)
            ? new ModuleExports(package, moduleScope, ExportedSymbols(package, moduleScope, package.DeclaredModules[moduleScope]
                .SelectMany(block => block.Members.Where(member => isSameLibrary || !block.Hidden.Contains(member) && !ReturnedValue.IsIn(block, member)).Concat<Stmt>(block.Imports)), true, ReturnedValue.NameIn(module)))
            : null;
    }

    /// <summary>
    /// Reports a named import the module does not provide, separating a member that exists but was
    /// never exported from one that does not exist at all. Without this the binding is left untyped
    /// and the name resolves to nil at runtime. Guarded through the pass cache because import types
    /// are propagated again after every package is typed, and the same specifier would otherwise be
    /// reported once per round. A module with syntax errors may be missing what follows from them, so
    /// only the errors themselves are reported.
    /// </summary>
    private static void ReportMissingImportMember(PassContext ctx, ResolvedImport import, ModuleExports exports, ImportSpecifier specifier)
    {
        MarkMissing(import.Package, specifier.Alias ?? specifier.Name);
        if (import.Module.File!.HasSyntaxErrors) return;
        if (!ctx.Cache.TryAdd($"import_member_missing:{import.File.Filename}:{specifier.Name.Span}", true)) return;

        var code = exports.Declares(specifier.Name.Name)
            ? Diagnostics.DiagnosticCode.ErrSymbolNotExported
            : Diagnostics.DiagnosticCode.ErrSymbolNotFound;

        ctx.Diag.Report(specifier.Name.Span, code, specifier.Name.Name, import.Import.Module.Name);
    }

    /// <summary>
    /// The symbols the statements of a module export by name. In a module that only declares,
    /// <paramref name="isDeclared"/>, every declaration is exported unless some are marked with
    /// <c>export</c>.
    /// </summary>
    private static Dictionary<string, SymID> ExportedSymbols(PackageContext package, ScopeID scope, IEnumerable<Stmt> statements, bool isDeclared, string? returned = null)
    {
        var body = statements.ToList();
        var exported = body.Any(statement => statement is ExportStmt) || !isDeclared
            ? body.OfType<ExportStmt>().Select(export => export.Declaration)
            : body.OfType<Decl>();
        var names = body.OfType<ImportStmt>().Where(import => import.IsReExport)
            .SelectMany(reExport => reExport.Specifiers).Select(specifier => specifier.Alias ?? specifier.Name)
            .Where(name => name.Name != returned)
            .Concat(exported.SelectMany(DeclaredNames));

        var symbols = new Dictionary<string, SymID>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (name.Sym != SymID.Invalid) symbols[name.Name] = name.Sym;
        }

        return symbols;
    }

    /// <summary>The names a declaration adds to its module.</summary>
    internal static IEnumerable<NameRef> DeclaredNames(Decl declaration) => declaration switch
    {
        FunctionDecl { NamePath.Count: > 0 } function => [function.NamePath[0]],
        LocalFunctionDecl function => [function.Name],
        LocalDecl local => local.Variables.Select(variable => variable.Name),
        ClassDecl declared => [declared.Name],
        InterfaceDecl declared => [declared.Name],
        EnumDecl declared => [declared.Name],
        DeclareFunctionDecl { NamePath.Count: 1, MethodName: null } function => [function.NamePath[0]],
        DeclareVariableDecl variable => [variable.Name],
        _ => [],
    };

    /// <summary>
    /// Copies the resolved type and what else the name of an import has from its export, such as whether
    /// <c>deep_freeze</c> protects what it holds, of <paramref name="source"/> (looked up in
    /// <paramref name="srcPkg"/>'s symbol arena) onto <paramref name="target"/>
    /// (looked up in <paramref name="tgtPkg"/>'s arena). The two arenas can be
    /// the same (intra-package import) or different (cross-package import,
    /// e.g. between two sibling source files); SymIDs are unique across the
    /// shared <c>SymAlloc</c> but every <see cref="PackageContext"/> only
    /// stores its own subset of <see cref="Symbol"/> records.
    /// </summary>
    internal static void CopySymbolType(PackageContext srcPkg, SymID source, PackageContext tgtPkg, SymID target)
    {
        if (source == SymID.Invalid || target == SymID.Invalid) return;
        if (!srcPkg.Syms.GetByID(source, out var srcSym)) return;
        if (!tgtPkg.Syms.GetByID(target, out var tgtSym)) return;
        if (srcSym.Type != TypID.Invalid)
            tgtSym.Type = srcSym.Type;
        tgtSym.Side = srcSym.Side;
        tgtSym.ImportedFrom = srcSym.ImportedFrom != SymID.Invalid ? srcSym.ImportedFrom : source;
        tgtSym.ImportedKind = srcSym.ImportedKind ?? srcSym.Kind;
        tgtSym.Flags |= srcSym.Flags & SymbolFlags.DeepFreeze;
    }

    /// <summary>Makes the name an import gives to an exported constant one, so it cannot be assigned to either.</summary>
    private static void CopyConstness(PackageContext exporting, SymID exported, PackageContext importing, SymID imported)
    {
        if (exporting.Syms.GetByID(exported, out var constant) && importing.Syms.GetByID(imported, out var symbol))
            symbol.Flags |= constant.Flags & (SymbolFlags.Const | SymbolFlags.Immutable);
    }

    /// <summary>
    /// Gives the name an import binds one more symbol for every overload the module has under the
    /// exported name, its own or passed on from another module, so a call through the import picks
    /// among all of them. Each takes its type from the overload it stands for, and the name itself
    /// from the first, as in the module; the call goes through the exported dispatcher.
    /// </summary>
    private static void LinkImportedOverloads(PassContext ctx, ResolvedImport import, ModuleExports exports, SymID exported, NameRef importName)
    {
        var target = import.Package;
        var cacheKey = $"import_overloads:{import.Import.ID}:{importName.Name}";
        if (!ctx.Cache.TryGetValue(cacheKey, out var cached) || cached is not List<(SymID Source, SymID Target)> links)
        {
            links = [];
            ctx.Cache[cacheKey] = links;
            if (!target.Syms.GetByID(importName.Sym, out var importSymbol) || importSymbol.DeclaringNode != import.Import.ID) return;
            if (!exports.Package.Syms.GetByID(exported, out var exportedSymbol)) return;

            var overloads = exports.Package.Scopes.LookupInScope(exportedSymbol.Owner, exportedSymbol.Name)
                .Where(overload => exports.Package.Syms.GetByID(overload, out var symbol) && symbol.Kind == SymbolKind.Function
                    && symbol.Flags.HasFlag(SymbolFlags.External) == exportedSymbol.Flags.HasFlag(SymbolFlags.External))
                .ToList();
            if (overloads.Count < 2) return;

            foreach (var overload in overloads)
            {
                var link = target.Syms.NewSymbol(SymbolKind.Function, importName.Name, importSymbol.Owner, TypID.Invalid, importSymbol.DeclaringNode);
                if (target.Syms.GetByID(link, out var linkSymbol)) target.Scopes.AddOverload(importSymbol, linkSymbol);
                links.Add((overload, link));
            }
        }

        if (links.Count > 0) CopySymbolType(exports.Package, links[0].Source, target, importName.Sym);
        foreach (var (source, link) in links)
            CopySymbolType(exports.Package, source, target, link);
    }
}
