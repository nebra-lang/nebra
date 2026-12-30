using Nebra.Compiler.Annotations;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// The bind declare pass is responsible for binding the declarations in the source code. It takes care of declaring
/// symbols and binding them with their nodes to their respective scopes.
/// </summary>
public sealed class BindDeclarePass() : Pass(PassName, PassScope.PerFile)
{
    public const string PassName = "BindDeclare";

    private const SymbolFlags BlockVariable = SymbolFlags.Local | SymbolFlags.Parameter;

    /// <summary>What <c>immutable_default</c> adds to the variables that hold one value for as long as they live.</summary>
    private SymbolFlags ImmutableByDefault => _context.Config.Rules.ImmutableDefault ? SymbolFlags.Immutable : SymbolFlags.None;

    private PassContext _context = null!;
    private PackageContext _package = null!;
    private ScopeID _fileScope = ScopeID.Invalid;

    /// <summary>The block each function written without <c>local</c> inside a block or function was declared in.</summary>
    private readonly Dictionary<SymID, ScopeID> _blockOfGlobal = new();

    /// <summary>Where the names bound by the named imports of this file come from.</summary>
    private readonly Dictionary<SymID, (ImportStmt Import, string Member)> _importedNames = new();

    public override bool Run(PassContext context)
    {
        if (context.Pkg == null || context.File == null) return false;

        _context = context;
        _package = context.Pkg;
        _fileScope = context.File.BindingScopeOverride ?? context.Pkg.Root;
        _importedNames.Clear();
        BindStatements(context.File.Hir.Body, _fileScope);
        if (context.File.Hir.Return != null) BindStatement(context.File.Hir.Return, _fileScope);
        return true;
    }

    #region Statements

    private void BindBlock(List<Stmt> statements, ScopeID parent) => BindStatements(statements, _package.Scopes.NewScope(parent));

    private void BindStatements(List<Stmt> statements, ScopeID scope)
    {
        _package.Scopes.BindBlock(statements, scope);
        for (var i = 0; i < statements.Count; i++)
        {
            statements[i] = AsAssignment(statements[i], scope);
            BindStatement(statements[i], scope);
        }
    }

    private void BindStatement(Stmt statement, ScopeID scope)
    {
        _package.Scopes.BindNode(statement.ID, scope);
        switch (statement)
        {
            case Decl declaration:
                BindDeclaration(declaration, scope);
                break;
            case ExportStmt export:
                if (scope != _fileScope) _context.Diag.Report(export.Span, DiagnosticCode.ErrNotAtTopLevel, "an export");
                BindDeclaration(export.Declaration, scope);
                if (export.Declaration is FunctionDecl { NamePath: [var exported] } && _package.Syms.GetByID(exported.Sym, out var symbol))
                    symbol.Flags &= ~SymbolFlags.Global;
                break;
            case ImportStmt import:
                if (import.IsReExport && scope != _fileScope) _context.Diag.Report(import.Span, DiagnosticCode.ErrNotAtTopLevel, "an export");
                BindImport(import, scope);
                break;
            case DoBlockStmt block:
                BindBlock(block.Body, scope);
                break;
            case TryStmt tryStatement:
                BindBlock(tryStatement.Body, scope);
                if (tryStatement.Catch != null) BindCatch(tryStatement.Catch, scope);
                if (tryStatement.Finally != null) BindBlock(tryStatement.Finally, scope);
                break;
            case WhileStmt loop:
                BindExpression(loop.Condition, scope);
                BindBlock(loop.Body, scope);
                break;
            case RepeatStmt loop:
                var repeatScope = _package.Scopes.NewScope(scope);
                BindStatements(loop.Body, repeatScope);
                BindExpression(loop.Condition, repeatScope);
                break;
            case IfStmt branch:
                BindExpression(branch.Condition, scope);
                BindBlock(branch.Body, scope);
                foreach (var elseIf in branch.ElseIfs)
                {
                    BindExpression(elseIf.Condition, scope);
                    BindBlock(elseIf.Body, scope);
                }

                if (branch.ElseBody != null) BindBlock(branch.ElseBody, scope);
                break;
            case NumericForStmt loop:
                BindExpression(loop.Start, scope);
                BindExpression(loop.Limit, scope);
                BindExpression(loop.Step, scope);
                BindLoopBody(loop, [loop.VarName], loop.Body, scope);
                break;
            case GenericForStmt loop:
                foreach (var iterator in loop.Iterators) BindExpression(iterator, scope);
                BindLoopBody(loop, loop.VarNames, loop.Body, scope);
                break;
            case MatchStmt match:
                BindExpression(match.Scrutinee, scope);
                foreach (var arm in match.Arms)
                {
                    var armScope = BindPattern(match, arm.Pattern, arm.Guard, scope);
                    BindStatements(arm.Body, armScope);
                }

                break;
            case DeferStmt { Block: { } deferred }:
                BindBlock(deferred, scope);
                break;
            default:
                foreach (var child in NodeTree.Children(statement)) BindExpression(child as Expr, scope);
                break;
        }
    }

    private void BindCatch(CatchClause clause, ScopeID scope)
    {
        var catchScope = _package.Scopes.NewScope(scope);
        _package.Scopes.BindNode(clause.ID, catchScope);
        if (clause.Name != null) Declare(catchScope, clause.Name, SymbolKind.Variable, clause.ID, BlockVariable);
        BindStatements(clause.Body, catchScope);
    }

    private void BindLoopBody(Stmt loop, List<NameRef> variables, List<Stmt> body, ScopeID scope)
    {
        var loopScope = _package.Scopes.NewScope(scope);
        _package.Scopes.BindNode(loop.ID, loopScope);
        foreach (var variable in variables) Declare(loopScope, variable, SymbolKind.Variable, loop.ID, Frozen(BlockVariable | ImmutableByDefault));
        BindStatements(body, loopScope);
    }

    /// <summary>
    /// Binds the pattern of a <c>match</c> arm with its guard and returns the scope of the arm,
    /// which holds the name the pattern gives the value.
    /// </summary>
    private ScopeID BindPattern(Node match, MatchPattern pattern, Expr? guard, ScopeID scope)
    {
        BindExpression(pattern.ValueExpr, scope);
        var armScope = _package.Scopes.NewScope(scope);
        if (pattern is { Kind: MatchPatternKind.TypeBinding, Binding: { } binding })
            Declare(armScope, binding, SymbolKind.Variable, match.ID, BlockVariable);
        BindExpression(guard, armScope);
        return armScope;
    }

    /// <summary>
    /// <c>function name()</c> sets what <c>name</c> means where it is written. When that is a local, a
    /// parameter or a function declared outside of the block, the statement assigns it instead of
    /// declaring a global function.
    /// </summary>
    private Stmt AsAssignment(Stmt statement, ScopeID scope)
    {
        if (statement is not FunctionDecl { NamePath: [var name], MethodName: null } function) return statement;

        _package.Scopes.BindNode(function.ID, scope);
        if (VariableAt(function, name) is not { } variable || IsOverload(variable, scope)) return statement;

        var value = new FunctionDefExpr(_context.NodeAlloc.Next(), function.Span, function.Parameters, function.ReturnType,
            function.Body, function.ReturnStmt, function.IsAsync) { TypeParams = function.TypeParams, IsNamed = true };
        return new AssignStmt(function.ID, function.Span, [new NameExpr(_context.NodeAlloc.Next(), name.Span, name)], [value]);
    }

    /// <summary>The variable or function of the program <paramref name="name"/> stands for where <paramref name="function"/> is written.</summary>
    private Symbol? VariableAt(FunctionDecl function, NameRef name)
    {
        var symbols = _package.Scopes.LookupAt(function.ID, name.Name, _package.Syms);
        if (symbols.Count == 0 || !_package.Syms.GetByID(symbols[^1], out var symbol)) return null;
        if ((symbol.Flags & (SymbolFlags.External | SymbolFlags.Static)) != 0) return null;

        var isVariable = (symbol.Flags & (SymbolFlags.Local | SymbolFlags.Parameter)) != 0;
        return isVariable || symbol.Kind == SymbolKind.Function ? symbol : null;
    }

    private bool IsOverload(Symbol symbol, ScopeID scope)
    {
        return symbol.Kind == SymbolKind.Function && _blockOfGlobal.GetValueOrDefault(symbol.ID, symbol.Owner) == scope;
    }

    private void BindImport(ImportStmt import, ScopeID scope)
    {
        _package.Scopes.BindNode(import.ID, scope);
        foreach (var specifier in import.Specifiers)
        {
            var name = specifier.Alias ?? specifier.Name;
            if (SharesName(scope, name, import, specifier.Name.Name)) continue;

            BindImportName(scope, name, import);
            _importedNames.TryAdd(name.Sym, (import, specifier.Name.Name));
        }

        if (import.Alias != null) BindImportName(scope, import.Alias, import);
    }

    /// <summary>
    /// Whether <paramref name="name"/> is bound to the same <paramref name="member"/> of the same
    /// module already, as in a file that both imports a name and passes it on with
    /// <c>export { x } from</c>. Both statements then stand for one name.
    /// </summary>
    private bool SharesName(ScopeID scope, NameRef name, ImportStmt import, string member)
    {
        if (!_package.Scopes.LookupOnlyCurrent(scope, name.Name, out var existing)
            || !_importedNames.TryGetValue(existing, out var earlier)
            || earlier.Import.IsReExport == import.IsReExport || earlier.Member != member || !IsSameModule(earlier.Import, import)
            || !_package.Syms.GetByID(existing, out var symbol)) return false;

        name.Sym = existing;
        if (!import.IsTypeImport) symbol.Flags &= ~SymbolFlags.TypeImport;
        return true;
    }

    private bool IsSameModule(ImportStmt first, ImportStmt second)
    {
        if (first.Module.Name == second.Module.Name) return true;
        if (Resolve(first) is not { } module || Resolve(second) is not { } other) return false;
        return ReferenceEquals(module, other)
            || module.FilePath != null && other.FilePath != null && module.DeclareModule == other.DeclareModule
                && string.Equals(Path.GetFullPath(module.FilePath), Path.GetFullPath(other.FilePath), SourcePaths.Comparison);

        ResolvedModule? Resolve(ImportStmt import) =>
            ModuleResolver.Of(_context).Resolve(import.Module.Name, _context.File!.Filename, _context.Pkgs, _context.Diag, _context.NodeAlloc);
    }

    /// <summary>
    /// Binds the name an import brings into <paramref name="scope"/>. A type the same package declares
    /// under that name from outside is used as it is, so <c>import { Vec2 }</c> names it instead of
    /// clashing with it. One that is declared for every file is hidden by the import, in this file only.
    /// </summary>
    private void BindImportName(ScopeID scope, NameRef name, ImportStmt import)
    {
        if (_package.Scopes.LookupOnlyCurrent(scope, name.Name, out var existing)
            && _package.Syms.ByID.TryGetValue(existing, out var symbol)
            && symbol.Flags.HasFlag(SymbolFlags.External)
            && symbol.Kind is SymbolKind.Class or SymbolKind.Interface or SymbolKind.Enum)
        {
            name.Sym = existing;
            return;
        }

        var isShared = _package.IsLibrary && scope == _package.Root;
        Declare(scope, name, SymbolKind.Variable, import.ID, (import.IsTypeImport ? SymbolFlags.TypeImport : ImmutableByDefault) | (isShared ? SymbolFlags.External : SymbolFlags.None));
    }

    #endregion

    #region Declarations

    private void BindDeclaration(Decl declaration, ScopeID scope)
    {
        switch (declaration)
        {
            case FunctionDecl function:
                if (function is { NamePath: [var name], MethodName: null }) DeclareGlobalFunction(name, function, scope);
                BindFunction(function.ID, scope, function.TypeParams, function.Parameters, function.ReturnType,
                    function.Body, function.ReturnStmt, function.MethodName != null ? function.ID : null);
                break;
            case LocalFunctionDecl function:
                Declare(scope, function.Name, SymbolKind.Function, function.ID, AsyncFlag(function.IsAsync), function.Annotations);
                BindFunction(function.ID, scope, function.TypeParams, function.Parameters, function.ReturnType, function.Body, function.ReturnStmt);
                break;
            case DeclareFunctionDecl function:
                if (function is { NamePath: [var signature], MethodName: null })
                    Declare(scope, signature, SymbolKind.Function, function.ID, AsyncFlag(function.IsAsync) | SymbolFlags.External | ConstantFlags(function.Annotations), function.Annotations);
                BindFunction(function.ID, scope, function.TypeParams, function.Parameters, function.ReturnType);
                break;
            case LocalDecl local:
                BindLocal(local, scope);
                break;
            case DeclareVariableDecl variable:
                Declare(scope, variable.Name, SymbolKind.Variable, variable.ID, SymbolFlags.External | ConstantFlags(variable.Annotations), variable.Annotations);
                break;
            case DeclareModuleDecl module:
                var moduleScope = BindModule(module, scope);
                foreach (var import in module.Imports) BindImport(import, moduleScope);
                foreach (var member in module.Members) BindDeclaration(member, moduleScope);
                break;
            case EnumDecl enumeration:
                Declare(scope, enumeration.Name, SymbolKind.Enum, enumeration.ID, ExternalFlag(enumeration.IsDeclare), enumeration.Annotations);
                _package.Scopes.BindNode(enumeration.ID, scope);
                foreach (var member in enumeration.Members) BindExpression(member.Value, scope);
                break;
            case ClassDecl declared:
                BindClass(declared, scope);
                break;
            case InterfaceDecl declared:
                BindInterface(declared, scope);
                break;
            case ExtendDecl extend:
                if (scope != _fileScope && !extend.IsDeclare) _context.Diag.Report(extend.Span, DiagnosticCode.ErrNotAtTopLevel, "an extend block");
                var extendScope = _package.Scopes.NewScope(scope);
                _package.Scopes.BindNode(extend.ID, extendScope);
                foreach (var method in extend.Methods)
                    BindFunction(null, extendScope, method.TypeParams, method.Parameters, method.ReturnType, method.Body, method.ReturnStmt, extend.ID);
                break;
            default:
                throw new InvalidOperationException($"Unsupported declaration type: {declaration.GetType().Name}");
        }
    }

    /// <summary>
    /// Declares a function written without <c>local</c>. It is a global wherever it is written, so
    /// the code after a block that declares one knows it too.
    /// </summary>
    private void DeclareGlobalFunction(NameRef name, FunctionDecl function, ScopeID scope)
    {
        Declare(_fileScope, name, SymbolKind.Function, function.ID, AsyncFlag(function.IsAsync) | SymbolFlags.Global, function.Annotations);
        if (scope != _fileScope) _blockOfGlobal[name.Sym] = scope;
    }

    private void BindLocal(LocalDecl local, ScopeID scope)
    {
        foreach (var value in local.Values) BindExpression(value, scope);

        foreach (var variable in local.Variables)
        {
            var flags = SymbolFlags.Local;
            if (variable.Attribute is "const" or "close") flags |= SymbolFlags.Const | SymbolFlags.Immutable;
            else if (local.IsMutable) flags |= SymbolFlags.Mutable;
            else flags |= ImmutableByDefault;

            Declare(scope, variable.Name, SymbolKind.Variable, local.ID, Frozen(flags), local.Annotations);
        }
    }

    /// <summary>The <paramref name="flags"/> of a variable, with what <c>deep_freeze</c> adds to an immutable one.</summary>
    private SymbolFlags Frozen(SymbolFlags flags) =>
        flags.HasFlag(SymbolFlags.Immutable) && _context.Config.Rules.DeepFreeze ? flags | SymbolFlags.DeepFreeze : flags;

    private void BindClass(ClassDecl declaration, ScopeID scope)
    {
        Declare(scope, declaration.Name, SymbolKind.Class, declaration.ID, ExternalFlag(declaration.IsDeclare), declaration.Annotations);
        var classScope = _package.Scopes.NewScope(scope);
        _package.Scopes.BindNode(declaration.ID, classScope);
        DeclareTypeParams(classScope, declaration.TypeParams);
        DeclareStaticMembers(declaration, classScope);

        foreach (var constructor in declaration.Constructors)
            BindFunction(null, classScope, constructor.TypeParams, constructor.Parameters, null, constructor.Body, constructor.ReturnStmt, declaration.ID);
        foreach (var method in declaration.Methods)
        {
            BindFunction(null, classScope, method.TypeParams, method.Parameters, method.ReturnType, method.Body, method.ReturnStmt,
                method.IsStatic ? null : declaration.ID);
        }

        foreach (var accessor in declaration.Accessors)
            BindFunction(null, classScope, accessor.TypeParams, accessor.Parameters, accessor.ReturnType, accessor.Body, accessor.ReturnStmt, declaration.ID);
        foreach (var field in declaration.Fields) BindExpression(field.DefaultValue, classScope);
    }

    /// <summary>
    /// Declares the static fields and functions of a class in its own scope, so the code of the
    /// class reaches them by name the way it would write <c>ClassName.member</c>.
    /// </summary>
    private void DeclareStaticMembers(ClassDecl declaration, ScopeID classScope)
    {
        foreach (var field in declaration.Fields.Where(field => field.IsStatic))
            Declare(classScope, field.Name, SymbolKind.Variable, declaration.ID, SymbolFlags.Static);
        foreach (var method in declaration.Methods.Where(method => method.IsStatic))
            Declare(classScope, method.Name, SymbolKind.Function, declaration.ID, SymbolFlags.Static);
    }

    private void BindInterface(InterfaceDecl declaration, ScopeID scope)
    {
        if (DeclaredInterface(scope, declaration) is { } existing)
        {
            declaration.Name.Sym = existing.ID;
            if (declaration.Annotations.Count > 0) existing.Side = BuiltinAnnotations.ExtractSide(declaration.Annotations);
        }
        else
        {
            var flags = declaration.IsIntrinsic ? SymbolFlags.External | SymbolFlags.Intrinsic : ExternalFlag(declaration.IsDeclare);
            Declare(scope, declaration.Name, SymbolKind.Interface, declaration.ID, flags, declaration.Annotations);
        }

        var interfaceScope = _package.Scopes.NewScope(scope);
        _package.Scopes.BindNode(declaration.ID, interfaceScope);
        DeclareTypeParams(interfaceScope, declaration.TypeParams);
        foreach (var method in declaration.Methods)
        {
            BindFunction(null, interfaceScope, method.TypeParams, method.Parameters, method.ReturnType, method.Body, method.ReturnStmt,
                method is { IsDefault: true, IsMethod: true } ? declaration.ID : null);
        }
    }

    /// <summary>
    /// The interface <paramref name="declaration"/> adds to, if one of the same name is already
    /// declared in <paramref name="scope"/>: a declaration file may extend an interface another one
    /// declares, such as the standard library's <c>MathLib</c> with the functions a game adds to
    /// <c>math</c>.
    /// </summary>
    private Symbol? DeclaredInterface(ScopeID scope, InterfaceDecl declaration)
    {
        if (!declaration.IsDeclare || !_package.Scopes.LookupOnlyCurrent(scope, declaration.Name.Name, out var existing)) return null;
        if (!_package.Syms.GetByID(existing, out var symbol) || symbol.Kind != SymbolKind.Interface) return null;
        return symbol.Flags.HasFlag(SymbolFlags.Intrinsic) ? null : symbol;
    }

    /// <summary>
    /// Gives a <c>declare module</c> its symbol and the scope its members are declared in. The name
    /// of a module is what an import writes after <c>from</c>, not a variable, so the symbol is in
    /// no scope. Another block for the same module declares its members beside those of the first.
    /// </summary>
    private ScopeID BindModule(DeclareModuleDecl module, ScopeID parent)
    {
        module.ModuleName.Sym = _package.Syms.NewSymbol(SymbolKind.Variable, module.ModuleName.Name, parent, TypID.Invalid, module.ID, SymbolFlags.External);
        if (_package.Syms.GetByID(module.ModuleName.Sym, out var symbol)) symbol.Side = BuiltinAnnotations.ExtractSide(module.Annotations);

        var scope = _package.DeclaredModules
            .Where(declared => declared.Value[0].ModuleName.Name == module.ModuleName.Name && _package.Scopes.ParentScope(declared.Key, out var declaredIn) && declaredIn == parent)
            .Select(declared => declared.Key)
            .FirstOrDefault(ScopeID.Invalid);
        if (scope == ScopeID.Invalid)
        {
            scope = _package.Scopes.NewScope(parent);
            _package.DeclaredModules[scope] = [];
        }

        _package.DeclaredModules[scope].Add(module);
        _package.Scopes.BindNode(module.ID, scope);
        return scope;
    }

    #endregion

    #region Functions and expressions

    /// <summary>
    /// Binds a function in a scope of its own: <c>self</c> where it is a method declared by
    /// <paramref name="selfOwner"/>, its type parameters, its parameters, whose default values may
    /// use each other, and its body. As <c>self</c> is written nowhere, it comes before every name
    /// that can clash with it.
    /// </summary>
    private void BindFunction(NodeID? function, ScopeID parent, List<TypeParamDef> typeParams, List<Parameter> parameters, TypeRef? returnType,
        List<Stmt>? body = null, ReturnStmt? returnStatement = null, NodeID? selfOwner = null)
    {
        var scope = _package.Scopes.NewScope(parent);
        if (function is { } id) _package.Scopes.BindNode(id, scope);
        if (selfOwner is { } owner) Declare(scope, new NameRef("self", TextSpan.Empty), SymbolKind.Variable, owner, SymbolFlags.Parameter);
        DeclareTypeParams(scope, typeParams);

        foreach (var parameter in parameters) Declare(scope, parameter.Name, SymbolKind.Variable, parameter.ID, SymbolFlags.Parameter);
        foreach (var parameter in parameters)
        {
            _package.Scopes.BindNode(parameter.ID, scope);
            BindExpression(parameter.DefaultValue, scope);
        }

        if (returnType != null) _package.Scopes.BindNode(returnType.ID, scope);
        if (body != null) BindStatements(body, scope);
        if (returnStatement != null) BindStatement(returnStatement, scope);
    }

    private void DeclareTypeParams(ScopeID scope, List<TypeParamDef> typeParams)
    {
        var names = new HashSet<string>();
        foreach (var parameter in typeParams)
        {
            if (names.Add(parameter.Name.Name)) Declare(scope, parameter.Name, SymbolKind.TypeParam, parameter.ID);
            else _context.Diag.Report(parameter.Span, DiagnosticCode.ErrDuplicateTypeParam, parameter.Name.Name);
        }
    }

    private void BindExpression(Expr? expression, ScopeID scope)
    {
        if (expression == null) return;

        _package.Scopes.BindNode(expression.ID, scope);
        switch (expression)
        {
            case FunctionDefExpr function:
                BindFunction(null, scope, function.TypeParams, function.Parameters, function.ReturnType, function.Body, function.ReturnStmt);
                return;
            case MatchExpr match:
                BindExpression(match.Scrutinee, scope);
                foreach (var arm in match.Arms) BindExpression(arm.Value, BindPattern(match, arm.Pattern, arm.Guard, scope));
                return;
            case TypeCheckExpr check:
                _package.Scopes.BindNode(check.TargetType.ID, scope);
                break;
            case TypeCastExpr cast:
                _package.Scopes.BindNode(cast.TargetType.ID, scope);
                break;
        }

        foreach (var child in NodeTree.Children(expression)) BindExpression(child as Expr, scope);
    }

    #endregion

    #region Symbols

    private static SymbolFlags AsyncFlag(bool isAsync) => isAsync ? SymbolFlags.Async : SymbolFlags.None;

    /// <summary>The flags of a declared variable or function that a generated declaration marks as a constant of its module.</summary>
    private SymbolFlags ConstantFlags(List<Annotation> annotations) =>
        BuiltinAnnotations.IsCompiledWith(annotations, BuiltinAnnotations.Constant) ? Frozen(SymbolFlags.Const | SymbolFlags.Immutable) : SymbolFlags.None;

    private static SymbolFlags ExternalFlag(bool isDeclared) => isDeclared ? SymbolFlags.External : SymbolFlags.None;

    /// <summary>
    /// Declares <paramref name="name"/> in <paramref name="scope"/> and points it at its symbol,
    /// which runs on the side a <c>@side(...)</c> among <paramref name="annotations"/> names.
    /// </summary>
    private void Declare(ScopeID scope, NameRef name, SymbolKind kind, NodeID declaration, SymbolFlags flags = SymbolFlags.None, List<Annotation>? annotations = null)
    {
        name.Sym = _package.Syms.NewSymbol(kind, name.Name, scope, TypID.Invalid, declaration, flags);
        _package.Scopes.DeclareSymbol(scope, name.Name, name.Sym, _package.Syms, name.Span);
        if (annotations is { Count: > 0 } && _package.Syms.GetByID(name.Sym, out var symbol)) symbol.Side = BuiltinAnnotations.ExtractSide(annotations);
    }

    #endregion
}
