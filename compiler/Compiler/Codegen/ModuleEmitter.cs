using System.Text.RegularExpressions;
using Nebra.Compiler.Declarations;
using Nebra.Compiler.Passes;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Codegen;

/// <summary>Writes the Lua module of one source file.</summary>
internal sealed partial class ModuleEmitter(PassContext ctx, PackageContext pkg, PreparsedFile file)
{
    /// <summary>What the statements of a function need to know about it.</summary>
    private sealed class FunctionContext
    {
        /// <summary>
        /// The value a <c>return</c> hands back before its own, set in the blocks of a try
        /// statement: it tells the try helper that the block returned instead of ending.
        /// </summary>
        public string? ReturnMarker { get; init; }

        /// <summary>Whether the function is a constructor, which returns the instance on every way out.</summary>
        public bool ReturnsSelf { get; init; }

        /// <summary>The variable holding the calls the function deferred, if it defers any.</summary>
        public string? DeferList { get; init; }

        public Stack<Loop> Loops { get; } = new();

        /// <summary>
        /// The jumps leaving the function for a loop around it, set where the rest of a block runs
        /// in a function of its own. Each hands back its number, and is made behind the call.
        /// </summary>
        public List<Stmt>? Jumps { get; init; }

        /// <summary>Whether a <c>continue</c> of the loop around the function has nothing left to skip behind the call.</summary>
        public bool EndsLoopBody { get; init; }
    }

    private readonly LuaGenerator _gen = new(ctx.Config);
    private readonly ConstantFolder _folder = new(LuaFeatureSet.For(ctx.Config.Target), LuaGenerator.ConcatOperator(ctx.Config));
    private readonly VariableUsage _usage = new(pkg, file.Hir);
    private readonly ModuleTable _table = new(file.Hir, pkg, LuaFeatureSet.For(ctx.Config.Target));
    private readonly Dictionary<ScopeID, string> _staticMemberTables = [];
    private readonly HashSet<SymID> _mentioned = [];
    private readonly HashSet<ExtensionMethodNode> _mentionedExtensions = [];
    private List<string> _declaredFirst = [];
    private readonly HashSet<SymID> _declaredByLoop = [];
    private readonly Dictionary<SymID, string> _renamed = [];
    private readonly HashSet<ExtensionMethodNode> _boundExtensions = [];
    private readonly Dictionary<ExtensionMethodNode, string> _extensionNames = [];
    private FunctionContext _function = new();
    private int _blockDepth;
    private bool _isLast;
    private bool _endsBlock;

    /// <summary>Writes the module and stores it in the file.</summary>
    public void Emit()
    {
        var identifiers = Identifiers().ToHashSet(StringComparer.Ordinal);
        var declared = _usage.Declared.Select(EmittedName).ToHashSet(StringComparer.Ordinal);
        identifiers.UnionWith(declared);
        _gen.ReserveUserNames(identifiers, declared);
        RenameHidingVariables();

        var body = file.Hir.Body;
        var exports = file.Hir.Return == null ? ExportedNames(body) : [];

        if (_table.IsNeeded) _gen.WriteStatement($"local {TableName} = {{}}");
        EmitReflectionPrelude();
        _exports = exports;
        EmitStatements(body, file.Hir.Return, exports.Count > 0);
        EmitExports();

        file.GeneratedLua = _gen.Finish();
        file.GeneratedLineSources = _gen.SourceLineMap();
        CheckLimits(file.GeneratedLua, file.GeneratedLineSources);
    }

    /// <summary>
    /// Reports Lua that would not load because of too many variables. <see cref="Passes.CheckLocalsPass"/>
    /// has reported the variables of the author by now, so what is one too many here is often one the compiler added.
    /// </summary>
    private void CheckLimits(string lua, int[] sourceLines)
    {
        if (LuaLimits.Find(lua, _gen.Features) is not { } excess) return;

        var line = Math.Max(sourceLines.ElementAtOrDefault(excess.Line), 1);
        var text = file.Content.Split('\n').ElementAtOrDefault(line - 1)?.TrimEnd() ?? "";
        var span = new TextSpan(file.Filename, line, text.Length - text.TrimStart().Length + 1, line, text.Length + 1);
        if (excess.IsUpvalue) ctx.Diag.Report(span, DiagnosticCode.ErrTooManyUpvalues, _gen.Features.MostUpvalues);
        else ctx.Diag.Report(span, DiagnosticCode.ErrTooManyLocals, _usage.Declared.FirstOrDefault(name => EmittedName(name) == excess.Name) is { } name ? $"'{name.Name}'" : "a variable the compiler needs here");
    }

    [GeneratedRegex(@"[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex Identifier();

    private IEnumerable<string> Identifiers() => Identifier().Matches(file.Content).Select(match => match.Value);

    #region Exports

    /// <summary>
    /// One exported binding: the name importers write, and the name it carries in the emitted
    /// chunk. The two differ once mangling renames top-level bindings, and the export table has to
    /// keep the first as its key or no importer could find it.
    /// </summary>
    private readonly record struct ExportName(string Source, string Emitted);

    /// <summary>The exports of the file while the statement returning them is not written.</summary>
    private List<ExportName> _exports = [];

    private List<DefaultExport> _defaultExports = [];

    private void EmitExports()
    {
        if (_exports is not { Count: > 0 } exports) return;

        _exports = [];
        EmitDefaultExports();
        var marker = _function.ReturnMarker != null ? _function.ReturnMarker + ", " : "";
        var setsGlobal = IsRuntimeGlobalRoot();
        var table = _gen.InternalName("__nebra_exports");
        _gen.BeginBlock(setsGlobal ? $"local {table} = {{" : $"return {marker}{{");
        for (var i = 0; i < exports.Count; i++)
            _gen.WriteLine($"{exports[i].Source} = {exports[i].Emitted}{(i < exports.Count - 1 ? "," : "")}");
        _gen.Dedent();
        _gen.WriteStatement("}");
        if (!setsGlobal) return;

        var template = string.IsNullOrWhiteSpace(ctx.Config.RuntimeExport) ? "_G[%name] = %value" : ctx.Config.RuntimeExport;
        _gen.WriteStatement(template.Replace("%name", LuaString.Quote(ctx.Config.RuntimeGlobal!)).Replace("%value", table));
        _gen.WriteStatement($"return {marker}{table}");
    }

    /// <summary>
    /// Whether the file is the root module of a package that declares a <c>runtime_global</c>: the
    /// <c>init</c> module of its source directory, which consumers import by the package's name.
    /// Its exports are then stored in that global through the configured <c>runtime_export</c>
    /// statement as well.
    /// </summary>
    private bool IsRuntimeGlobalRoot()
    {
        if (string.IsNullOrWhiteSpace(ctx.Config.RuntimeGlobal) || file.Filename == null) return false;

        var root = Path.GetFullPath(Path.Combine(ctx.Config.ProjectRoot, ctx.Config.Source, "init.neb"));
        return Path.GetFullPath(file.Filename) == root;
    }

    private List<ExportName> ExportedNames(List<Stmt> statements)
    {
        var names = new List<ExportName>();
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case ExtendDecl { IsExported: true, IsDeclare: false } extend:
                    names.AddRange(extend.Methods.Where(member => member.LuaName.Length > 0).Select(member => new ExportName(member.LuaName, member.LuaName)));
                    break;
                case ImportStmt { IsReExport: true } reExport:
                    names.AddRange(reExport.Specifiers
                        .Where(specifier => !IsCompileTimeOnly(specifier))
                        .Select(specifier => Exported(specifier.Alias ?? specifier.Name)));
                    break;
                case ExportStmt { Declaration: FunctionDecl { NamePath: [var name, ..] } }:
                    names.Add(Exported(name));
                    break;
                case ExportStmt { Declaration: LocalFunctionDecl function }:
                    names.Add(Exported(function.Name));
                    break;
                case ExportStmt { Declaration: LocalDecl local }:
                    names.AddRange(local.Variables.Select(variable => Exported(variable.Name)));
                    break;
                case ExportStmt { Declaration: EnumDecl { IsDeclare: false } enumeration }:
                    names.Add(Exported(enumeration.Name));
                    break;
                case ExportStmt { Declaration: ClassDecl { IsDeclare: false } declaration }:
                    names.Add(Exported(declaration.Name));
                    break;
            }
        }

        _defaultExports = DefaultExports(statements);
        names.AddRange(_defaultExports.Select(export => new ExportName(export.Name, _gen.InternalName(export.Name))));
        return names.DistinctBy(name => name.Source).ToList();
    }

    private ExportName Exported(NameRef name) => new(name.Name, EmittedName(name));

    #endregion

    #region Declarations

    /// <summary>
    /// The start of a statement binding <paramref name="name"/>: <paramref name="keyword"/> with
    /// <c>local</c> in front. Code written before may refer to the name, such as a function calling
    /// one declared further down; its local is then declared at the start of the block, and the
    /// statement assigns it.
    /// </summary>
    private string Binding(NameRef name, string keyword = "")
    {
        return _table.Contains(name)
            ? keyword + EmittedName(name)
            : Binding(EmittedName(name), keyword, _mentioned.Contains(name.Sym), _declaredByLoop.Contains(name.Sym));
    }

    private string Binding(ExtensionMethodNode extension, string keyword = "")
    {
        return Binding(EmittedName(extension), keyword, _mentionedExtensions.Contains(extension), isDeclared: false);
    }

    private string Binding(string name, string keyword, bool isMentioned, bool isDeclared)
    {
        if (isMentioned && !isDeclared) _declaredFirst.Add(name);
        return (isMentioned || isDeclared ? "" : "local ") + keyword + name;
    }

    /// <summary>
    /// Whether a statement declares a function other files reach as a global. The inputs of a REPL
    /// share nothing but globals, so there an exported function is one as well.
    /// </summary>
    private bool IsGlobalFunction(Stmt statement) =>
        statement is FunctionDecl || (ctx.Config.ReplMode && statement is ExportStmt { Declaration: FunctionDecl });

    #endregion

    #region Statements

    /// <summary>
    /// Writes the statements of a block, the last of which is <paramref name="returnStatement"/>
    /// if there is one. <paramref name="isFollowed"/> tells that generated code closes the block.
    /// What the code of the block refers to above its declaration is declared in front of it.
    /// </summary>
    private void EmitStatements(List<Stmt> statements, ReturnStmt? returnStatement = null, bool isFollowed = false)
    {
        var start = _gen.NextStatement;
        var enclosing = _declaredFirst;
        _declaredFirst = [];
        var enclosingImports = _imports;
        _imports = [];
        var overloads = PlanOverloads(statements);
        EmitBlockStatements(statements, returnStatement, isFollowed);
        ForgetOverloads(overloads);
        EmitImports();
        _imports = enclosingImports;
        if (_declaredFirst.Count > 0) _gen.InsertStatement(start, "local " + string.Join(", ", _declaredFirst));
        _declaredFirst = enclosing;
    }

    private void EmitBlockStatements(List<Stmt> statements, ReturnStmt? returnStatement, bool isFollowed)
    {
        _blockDepth++;
        for (var i = 0; i < statements.Count; i++)
        {
            var statement = statements[i];
            _isLast = i == statements.Count - 1 && returnStatement == null;
            _endsBlock = _isLast && !isFollowed;

            if (_overloadGroups.TryGetValue(statement, out var overload)) EmitOverload(statement, overload);
            else EmitStatement(statement);
            if (_blockDepth == 1) EmitReflectionFor(statement);

            if (!ClosesByHand(statement)) continue;
            EmitClosing((LocalDecl)statement, statements[(i + 1)..], returnStatement);
            if (returnStatement == null) EmitEndLabels(statements[..i], statements[(i + 1)..]);
            returnStatement = null;
            break;
        }

        if (returnStatement != null)
        {
            _isLast = true;
            _endsBlock = !isFollowed;
            EmitStatement(returnStatement);
        }

        _blockDepth--;
    }

    private void EmitStatement(Stmt statement)
    {
        if (ShouldStrip(statement)) return;

        _gen.MarkSourceLine(statement.Span.StartLn);
        switch (statement)
        {
            case FunctionDecl function:
                EmitFunctionDecl(function);
                break;
            case LocalFunctionDecl function:
                EmitLocalFunction(function);
                break;
            case LocalDecl local:
                EmitLocal(local);
                break;
            case AssignStmt assignment:
                EmitAssignment(assignment);
                break;
            case ExprStmt { Expression: SuperCallExpr call }:
                EmitSuperCall(call);
                break;
            case ExprStmt check when _loopConditions.TryGetValue(check, out var variable):
                EmitLoopCondition(check.Expression, variable);
                break;
            case ExprStmt expression:
                EmitExpressionStatement(expression.Expression);
                break;
            case DoBlockStmt block when _continuedParts.TryGetValue(block, out var condition):
                EmitContinuedPart(block.Body, condition);
                break;
            case DoBlockStmt block:
                _gen.BeginBlock("do");
                EmitStatements(block.Body);
                _gen.EndBlock();
                break;
            case WhileStmt loop:
                EmitWhile(loop);
                break;
            case RepeatStmt loop:
                EmitRepeat(loop);
                break;
            case IfStmt branch:
                EmitIf(branch);
                break;
            case NumericForStmt loop:
                EmitNumericFor(loop.VarName, loop.Start, loop.Limit, loop.Step, loop.Body);
                break;
            case GenericForStmt loop:
                EmitGenericFor(loop);
                break;
            case ReturnStmt returnStatement:
                EmitReturn(returnStatement.Values);
                break;
            case TryStmt tryStatement:
                EmitTry(tryStatement);
                break;
            case BreakStmt breakStatement:
                EmitBreak(breakStatement);
                break;
            case ContinueStmt continueStatement:
                EmitContinue(continueStatement);
                break;
            case DeferStmt defer:
                EmitDefer(defer);
                break;
            case GuardStmt guard:
                EmitGuard(guard);
                break;
            case GotoStmt jump:
                if (_gen.Features.HasGoto) EmitJump("goto " + jump.LabelName.Name);
                break;
            case LabelStmt label:
                if (_gen.Features.HasGoto) _gen.WriteStatement($"::{label.Name.Name}::");
                break;
            case ImportStmt import:
                PlanImport(import);
                break;
            case ExportStmt { Declaration: FunctionDecl { NamePath: [var name], MethodName: null } function } when !ctx.Config.ReplMode:
                EmitFunction(Binding(name, "function "), function.Parameters, function.Body, function.ReturnStmt, function.IsAsync);
                break;
            case ExportStmt export:
                EmitStatement(export.Declaration);
                break;
            case EnumDecl { IsDeclare: false } enumeration:
                EmitEnum(enumeration);
                break;
            case ClassDecl { IsDeclare: false } declaration:
                EmitClass(declaration);
                break;
            case ExtendDecl { IsDeclare: false } extend:
                EmitExtend(extend);
                break;
            case MatchStmt match:
                EmitMatch(match);
                break;
        }
    }

    private bool ShouldStrip(Stmt statement)
    {
        if (!ctx.Config.Code.StripUnused) return false;
        return statement switch
        {
            LocalFunctionDecl function => IsUnused(function.Name),
            LocalDecl local => local.Variables.All(variable => IsUnused(variable.Name)),
            _ => false,
        };
    }

    private bool IsUnused(NameRef name) => pkg.Syms.GetByID(name.Sym, out var symbol) && symbol.Flags.HasFlag(SymbolFlags.Unused);

    /// <summary>
    /// The members of an enum as they are known at compile time. A member's value is part of its
    /// type, so code using the member without the enum's name agrees with the table.
    /// </summary>
    private void EmitEnum(EnumDecl enumeration)
    {
        if (!TryResolveType<EnumType>(enumeration.Name, out var type)) return;

        var members = type.Members.Select(member => $"{member.Name} = {ConstantText(member.Value)}");
        _gen.WriteStatement($"{Binding(enumeration.Name)} = {{ {string.Join(", ", members)} }}");
    }

    /// <summary>Lua source for the value of an enum member.</summary>
    private string ConstantText(object? value) => _folder.Write(value).ToString();

    #endregion

    #region Imports

    /// <summary>
    /// An import and the place it is written at once the code after it shows which of its names are
    /// used, which cannot be told in an annotation file, whose names are not resolved.
    /// <paramref name="Whole"/> is the variable the module itself is stored in.
    /// </summary>
    private sealed record PlannedImport(LuaGenerator.Position Place, int SourceLine, string Module, bool IsGlobal, ImportedName? Whole, List<ImportedName> Members)
    {
        public string? Temporary { get; init; }
    }

    /// <summary>A name an import binds: the start of the statement doing so and the member it reads.</summary>
    private sealed record ImportedName(string Target, string Member, Func<bool> IsUsed);

    private List<PlannedImport> _imports = [];

    private void PlanImport(ImportStmt import)
    {
        if (import.IsTypeOnly || import.IsTypeImport) return;

        var runtimeGlobal = RuntimeGlobalOf(import);
        var module = runtimeGlobal ?? _gen.ImportExpression(ModulePathOf(import));
        var extensions = ImportedExtensions(import).Select(extension => new ImportedName(Binding(extension), extension.LuaName, () => true)).ToList();
        var keepsAll = !ctx.Config.Code.StripUnused || import.IsReExport || _defaultExports.Count > 0;
        var isWhole = import.Kind is ImportKind.Default or ImportKind.Namespace;
        var whole = !isWhole ? null
            : import.Alias == null ? new ImportedName("local " + import.Module.Name, import.Module.Name, () => true)
            : new ImportedName(Binding(import.Alias), EmittedName(import.Alias), () => extensions.Count > 0 || IsUsed(import.Alias));
        var members = isWhole ? extensions : import.Specifiers
            .Where(specifier => !IsCompileTimeOnly(specifier))
            .Select(specifier => (specifier.Name, Bound: specifier.Alias ?? specifier.Name))
            .Select(specifier => new ImportedName(Binding(specifier.Bound), specifier.Name.Name, () => IsUsed(specifier.Bound)))
            .Concat(extensions)
            .ToList();
        _imports.Add(new PlannedImport(_gen.NextStatement, import.Span.StartLn, module, runtimeGlobal != null, whole, members)
        {
            Temporary = whole == null && members.Count > 1 || !IsCall(module) ? _gen.FreshTemp("_mod") : null,
        });

        bool IsUsed(NameRef name) => keepsAll || _mentioned.Contains(name.Sym) || _mentioned.Contains(SymID.Invalid);
    }

    /// <summary>Writes the imports of a block in front of the code that followed them, from the last to the first so each still finds its place.</summary>
    private void EmitImports()
    {
        foreach (var import in Enumerable.Reverse(_imports))
        {
            foreach (var statement in StatementsOf(import).Reverse()) _gen.InsertStatement(import.Place, statement, import.SourceLine);
        }
    }

    /// <summary>The statements binding the names of an import that are used. The module is loaded without them as well.</summary>
    private IEnumerable<string> StatementsOf(PlannedImport import)
    {
        var members = import.Members.Where(member => member.IsUsed()).ToList();
        if (import.Whole?.IsUsed() == true)
            return [$"{import.Whole.Target} = {import.Module}", .. members.Select(member => $"{member.Target} = {import.Whole.Member}.{member.Member}")];

        return members switch
        {
            [] => [import.IsGlobal ? $"{_gen.Global("assert")}({import.Module})" : import.Module],
            [var member] when IsCall(import.Module) => [$"{member.Target} = {import.Module}.{member.Member}"],
            _ => [$"local {import.Temporary} = {import.Module}", .. members.Select(member => $"{member.Target} = {import.Temporary}.{member.Member}")],
        };
    }

    /// <summary>
    /// Whether <paramref name="text"/> is nothing but a call such as <c>require("x")</c>, which can
    /// stand as a statement and have a member read off its result.
    /// </summary>
    private static bool IsCall(string text)
    {
        var start = text.IndexOf('(');
        if (start <= 0 || !text[..start].All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or ':')) return false;

        var (depth, quote) = (0, '\0');
        for (var index = start; index < text.Length; index++)
        {
            var character = text[index];
            if (quote != '\0')
            {
                if (character == '\\') index++;
                else if (character == quote) quote = '\0';
            }
            else if (character is '"' or '\'')
            {
                quote = character;
            }
            else if (character is '(' or ')')
            {
                depth += character == '(' ? 1 : -1;
                if (depth == 0) return index == text.Length - 1;
            }
        }

        return false;
    }

    /// <summary>
    /// The global an import reads instead of loading a file, when it imports the root module of a
    /// package that declares a <c>runtime_global</c>. A missing global fails with the package's
    /// name rather than as an index of <c>nil</c> wherever an imported name is used.
    /// </summary>
    private string? RuntimeGlobalOf(ImportStmt import)
    {
        if (ResolvedImport(import) is not { RuntimeGlobal: not null, IsPackageRoot: true } resolved) return null;

        var message = $"the package '{resolved.RuntimePackage}' is not loaded: the global {resolved.RuntimeGlobal} is missing";
        return $"{resolved.RuntimeGlobal} or {_gen.Global("error")}({LuaString.Quote(message)}, 0)";
    }

    /// <summary>The path an import loads its module by: that of the file for the project's own modules, any other as written.</summary>
    private string ModulePathOf(ImportStmt import)
    {
        return ctx.Config.Code.ImportPath != "relative" && ResolvedImport(import) is { DeclareModule: null, FilePath: { } path }
            ? new ModuleNames(ctx).OwnPathOf(path) ?? import.Module.Name
            : import.Module.Name;
    }

    private ResolvedModule? ResolvedImport(ImportStmt import)
    {
        return ctx.Cache.TryGetValue($"import_resolved:{file.Filename}:{import.Module.Name}", out var entry) ? entry as ResolvedModule : null;
    }

    /// <summary>
    /// Reports whether an imported name exists only at compile time. An interface has no runtime
    /// representation, so binding it would read a field the exporting module never wrote, and in a
    /// module that exports nothing else <c>require</c> returns <c>true</c> and the read fails
    /// outright. The module is still loaded, so its side effects are unaffected.
    /// </summary>
    private bool IsCompileTimeOnly(ImportSpecifier specifier)
    {
        return IsInterface(specifier.Name) || (specifier.Alias != null && IsInterface(specifier.Alias));

        bool IsInterface(NameRef name) =>
            pkg.Syms.GetByID(name.Sym, out var symbol) && (symbol.ImportedKind ?? symbol.Kind) == SymbolKind.Interface;
    }

    #endregion

    #region Names

    /// <summary>The table holding the names <see cref="ModuleTable"/> chose.</summary>
    private string TableName => _gen.InternalName("__nebra_module");

    /// <summary>
    /// The name code refers to <paramref name="name"/> by. A declaration written later finds that it
    /// is mentioned already, see <see cref="Binding(NameRef, string)"/>.
    /// </summary>
    private string ResolveName(NameRef name)
    {
        _mentioned.Add(name.Sym);
        return EmittedName(name);
    }

    /// <summary>The name of the function holding <paramref name="extension"/> for code that calls it.</summary>
    private string ResolveExtension(ExtensionMethodNode extension)
    {
        _mentionedExtensions.Add(extension);
        return EmittedName(extension);
    }

    /// <summary>
    /// The name of the function holding <paramref name="extension"/> in this file. Two modules may
    /// have members of the same name, one of which is then bound to another one here.
    /// </summary>
    private string EmittedName(ExtensionMethodNode extension)
    {
        if (_extensionNames.Count == 0)
        {
            foreach (var own in file.Hir.Body.OfType<ExtendDecl>().SelectMany(extend => extend.Methods)) _extensionNames[own] = own.LuaName;
        }

        if (_extensionNames.TryGetValue(extension, out var name)) return name;
        return _extensionNames[extension] = extension.IsGlobal || !_extensionNames.ContainsValue(extension.LuaName) ? extension.LuaName : _gen.FreshTemp(extension.LuaName + "_");
    }

    /// <summary>The name <paramref name="name"/> carries in the generated code.</summary>
    private string EmittedName(NameRef name)
    {
        if (name.Sym == SymID.Invalid) return name.Name;
        if (_renamed.TryGetValue(name.Sym, out var renamed)) return renamed;
        if (StaticMemberTable(name.Sym) is { } table) return $"{table}.{name.Name}";

        var emitted = ctx.Names.MangledName(name.Sym) ?? name.Name;
        if (_table.Contains(name)) return $"{TableName}.{emitted}";
        if (_fieldDefaultNames == null || !_fieldDefaultNames.TryGetValue(emitted, out var used) || used == name.Sym) return emitted;

        return _renamed[name.Sym] = _gen.FreshTemp(emitted + "_");
    }

    /// <summary>
    /// The emitted name of the class table a static member is stored on, when <paramref name="sym"/>
    /// is a static member reached by its bare name inside its class.
    /// </summary>
    private string? StaticMemberTable(SymID sym)
    {
        if (!pkg.Syms.GetByID(sym, out var symbol) || !symbol.Flags.HasFlag(SymbolFlags.Static)) return null;
        return _staticMemberTables.GetValueOrDefault(symbol.Owner);
    }

    private bool TryResolveType<T>(NameRef name, out T type) where T : IR.Type
    {
        type = null!;
        if (!pkg.Syms.GetByID(name.Sym, out var symbol) || !ctx.Types.GetByID(symbol.Type, out var resolved) || resolved is not T typed) return false;

        type = typed;
        return true;
    }

    private bool IsExternal(NameRef name) => pkg.Syms.GetByID(name.Sym, out var symbol) && symbol.Flags.HasFlag(SymbolFlags.External);

    #endregion
}
