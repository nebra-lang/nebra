using System.Text.RegularExpressions;
using Nebra.Compiler.Passes;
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
    private readonly Dictionary<ScopeID, string> _staticMemberTables = [];
    private readonly HashSet<string> _forwardDeclared = [];
    private readonly HashSet<SymID> _declaredByLoop = [];
    private readonly Dictionary<SymID, string> _renamed = [];
    private readonly HashSet<string> _boundExtensions = [];
    private FunctionContext _function = new();
    private int _blockDepth;
    private bool _isLast;
    private bool _endsBlock;

    /// <summary>Writes the module and stores it in the file.</summary>
    public void Emit()
    {
        var identifiers = Identifiers().ToHashSet(StringComparer.Ordinal);
        var declared = _usage.Declared.Select(ResolveName).ToHashSet(StringComparer.Ordinal);
        identifiers.UnionWith(declared);
        _gen.ReserveUserNames(identifiers, declared);

        var body = file.Hir.Body;
        var exports = file.Hir.Return == null ? ExportedNames(body) : [];

        EmitReflectionPrelude();
        EmitForwardDeclarations(body);
        _exports = exports;
        EmitStatements(body, file.Hir.Return, exports.Count > 0);
        EmitExports();

        file.GeneratedLua = _gen.Finish();
        file.GeneratedLineSources = _gen.SourceLineMap();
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

    private ExportName Exported(NameRef name) =>
        new(name.Name, _overloadDispatchers.TryGetValue(name.Sym, out var dispatcher) ? dispatcher : ResolveName(name));

    #endregion

    #region Forward Declarations

    /// <summary>
    /// Declares every class, enum and local or exported function of the file that code above it
    /// refers to before the first statement, so a function reaches one written further down. Its
    /// declaration then assigns the local instead of opening a new one. The inputs of a REPL share
    /// nothing but globals, so there an exported function stays one.
    /// </summary>
    private void EmitForwardDeclarations(List<Stmt> body)
    {
        foreach (var group in OverloadGroups(body)) RegisterOverloadVariants(group);

        var firstUses = FirstUses();
        var names = new List<string>();
        for (var i = 0; i < body.Count; i++)
        {
            foreach (var (source, emitted, isUnnamed) in ForwardDeclarable(body[i]))
            {
                var isUsedAbove = isUnnamed ? i > 0 : firstUses.TryGetValue(source.Name, out var first) && IsBefore(first, source.Span);
                if (isUsedAbove && !HidesGlobal(source) && _forwardDeclared.Add(emitted)) names.Add(emitted);
            }
        }

        if (names.Count > 0) _gen.WriteStatement("local " + string.Join(", ", names));
    }

    /// <summary>
    /// The names <paramref name="statement"/> binds that can be declared before it, as written
    /// and as emitted. An operator of an extension is used without being named.
    /// </summary>
    private IEnumerable<(NameRef Source, string Emitted, bool IsUnnamed)> ForwardDeclarable(Stmt statement)
    {
        switch (statement is ExportStmt export ? export.Declaration : statement)
        {
            case ClassDecl { IsDeclare: false } declaration:
                yield return (declaration.Name, ResolveName(declaration.Name), false);
                break;
            case EnumDecl { IsDeclare: false } enumeration:
                yield return (enumeration.Name, ResolveName(enumeration.Name), false);
                break;
            case ExtendDecl { IsDeclare: false } extend:
                foreach (var member in extend.Methods.Where(member => member.LuaName.Length > 0))
                    yield return (member.Name, member.LuaName, member.Kind == ExtensionMemberKind.Operator);
                break;
            case LocalFunctionDecl or FunctionDecl when FunctionName(statement) is { } name:
                if (_overloadVariants.TryGetValue(name.Sym, out var variant)) yield return (name, variant, false);
                if (!IsGlobalFunction(statement))
                    yield return (name, _overloadDispatchers.GetValueOrDefault(name.Sym) ?? ResolveName(name), false);
                break;
        }
    }

    /// <summary>Where each identifier stands in the source for the first time, comments and strings included.</summary>
    private Dictionary<string, (int Line, int Column)> FirstUses()
    {
        var uses = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        var (line, lineStart, position) = (1, 0, 0);
        foreach (Match match in Identifier().Matches(file.Content))
        {
            for (; position < match.Index; position++)
            {
                if (file.Content[position] != '\n') continue;
                line++;
                lineStart = position + 1;
            }

            uses.TryAdd(match.Value, (line, match.Index - lineStart + 1));
        }

        return uses;
    }

    private static bool IsBefore((int Line, int Column) use, Diagnostics.TextSpan declaration) =>
        use.Line < declaration.StartLn || (use.Line == declaration.StartLn && use.Column < declaration.StartCol);

    /// <summary>
    /// Whether a function takes the name of a global, such as a <c>local function print</c> that
    /// calls the original. Code above it means the global, so its local must not exist yet.
    /// </summary>
    private bool HidesGlobal(NameRef name) =>
        pkg.Syms.Library?.ByID.Values.Any(symbol => symbol.Name == name.Name && symbol.Flags.HasFlag(SymbolFlags.External)) == true;

    /// <summary>Whether a top-level declaration of <paramref name="name"/> assigns a local declared before.</summary>
    private bool IsForwardDeclared(string name) => _blockDepth == 1 && _forwardDeclared.Contains(name);

    /// <summary>Whether a statement declares a function other files reach as a global.</summary>
    private bool IsGlobalFunction(Stmt statement) =>
        statement is FunctionDecl || (ctx.Config.ReplMode && statement is ExportStmt { Declaration: FunctionDecl });

    /// <summary>
    /// The start of a statement binding <paramref name="name"/>: <paramref name="keyword"/> alone
    /// if its local exists already, with <c>local</c> in front if not.
    /// </summary>
    private string Binding(string name, string keyword = "") => (IsForwardDeclared(name) ? keyword : "local " + keyword) + name;

    #endregion

    #region Statements

    /// <summary>
    /// Writes the statements of a block, the last of which is <paramref name="returnStatement"/>
    /// if there is one. <paramref name="isFollowed"/> tells that generated code closes the block.
    /// </summary>
    private void EmitStatements(List<Stmt> statements, ReturnStmt? returnStatement = null, bool isFollowed = false)
    {
        _blockDepth++;
        var overloads = PlanOverloads(statements);
        for (var i = 0; i < statements.Count; i++)
        {
            var statement = statements[i];
            _isLast = i == statements.Count - 1 && returnStatement == null;
            _endsBlock = _isLast && !isFollowed;

            if (overloads != null && overloads.TryGetValue(statement, out var overload)) EmitOverload(statement, overload);
            else EmitStatement(statement);
            if (_blockDepth == 1) EmitReflectionFor(statement);

            if (!ClosesByHand(statement)) continue;
            EmitClosing((LocalDecl)statement, statements[(i + 1)..], returnStatement);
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
            case ExprStmt expression:
                EmitExpressionStatement(expression.Expression);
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
                EmitImport(import);
                break;
            case ExportStmt { Declaration: FunctionDecl { NamePath: [var name], MethodName: null } function } when !ctx.Config.ReplMode:
                EmitFunction(Binding(ResolveName(name), "function "), function.Parameters, function.Body, function.ReturnStmt, function.IsAsync);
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
            ImportStmt { Kind: ImportKind.SideEffect } => false,
            ImportStmt { Alias: { } alias } => IsUnused(alias),
            ImportStmt import => import.Specifiers.Count > 0 && import.Specifiers.All(specifier => IsUnused(specifier.Alias ?? specifier.Name)),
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

        var name = ResolveName(enumeration.Name);
        var members = type.Members.Select(member => $"{member.Name} = {ConstantText(member.Value)}");
        _gen.WriteStatement($"{Binding(name)} = {{ {string.Join(", ", members)} }}");
    }

    /// <summary>Lua source for the value of an enum member.</summary>
    private string ConstantText(object? value) => _folder.Literal(new ConstantFolder.Constant(value))?.ToString() ?? "nil";

    #endregion

    #region Imports

    private void EmitImport(ImportStmt import)
    {
        if (import.IsTypeOnly || import.IsTypeImport) return;

        var runtimeGlobal = RuntimeGlobalOf(import);
        var module = runtimeGlobal ?? _gen.ImportExpression(ImportPathOf(import));
        var extensions = ImportedExtensions(import);

        if (import.Kind is ImportKind.Default or ImportKind.Namespace)
        {
            var alias = import.Alias != null ? ResolveName(import.Alias) : import.Module.Name;
            _gen.WriteStatement($"local {alias} = {module}");
            EmitExtensionBindings(alias, extensions);
            return;
        }

        var bindings = import.Specifiers
            .Where(specifier => !IsCompileTimeOnly(specifier))
            .Select(specifier => (Local: ResolveName(specifier.Alias ?? specifier.Name), Member: specifier.Name.Name))
            .Concat(extensions.Select(extension => (Local: extension.LuaName, Member: extension.LuaName)))
            .ToList();
        switch (bindings.Count)
        {
            case 0:
                _gen.WriteStatement(runtimeGlobal != null ? $"{_gen.Global("assert")}({module})" : module);
                break;
            case 1 when IsCall(module):
                _gen.WriteStatement($"local {bindings[0].Local} = {module}.{bindings[0].Member}");
                break;
            default:
            {
                var temporary = _gen.FreshTemp("_mod");
                _gen.WriteStatement($"local {temporary} = {module}");
                foreach (var (local, member) in bindings) _gen.WriteStatement($"local {local} = {temporary}.{member}");
                break;
            }
        }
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

    /// <summary>
    /// The path an import loads its module by. With <c>import_path = "root"</c>, one of the
    /// project's own modules is named by its path from the source root, which the output mirrors,
    /// so every importer names it the same way; anything else keeps the path as written.
    /// </summary>
    private string ImportPathOf(ImportStmt import)
    {
        if (ctx.Config.Code.ImportPath != "root") return import.Module.Name;
        if (ResolvedImport(import) is not { Kind: ModuleKind.NebraSource, FilePath: { } filePath }) return import.Module.Name;

        var sourceRoot = Path.GetFullPath(Path.Combine(ctx.Config.ProjectRoot, ctx.Config.Source));
        var relative = Path.GetRelativePath(sourceRoot, Path.GetFullPath(filePath));
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)) return import.Module.Name;

        return Path.ChangeExtension(relative, null).Replace(Path.DirectorySeparatorChar, '/');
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

    private string ResolveName(NameRef name)
    {
        if (name.Sym == SymID.Invalid) return name.Name;
        if (_renamed.TryGetValue(name.Sym, out var renamed)) return renamed;
        if (StaticMemberTable(name.Sym) is { } table) return $"{table}.{name.Name}";

        var emitted = ctx.Names.GetMangled(name.Sym, out var mangled) ? mangled : name.Name;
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
