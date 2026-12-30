using Nebra.Compiler.Codegen;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// The resolve names pass is responsible for resolving all names in the source code. All usages of a name get
/// transformed and resolved through symbol IDs for later simple renaming/mangling. It also handles scope resolution
/// for symbols and checks if the usages are valid. The names of declarations already have their symbols.
/// </summary>
public sealed partial class ResolveNamesPass() : Pass(PassName, PassScope.PerFile)
{
    public const string PassName = "ResolveNames";

    private PassContext _context = null!;
    private PackageContext _package = null!;

    /// <summary>
    /// Set while the body of a static class function is resolved, naming it, so a <c>self</c>
    /// written there is reported for what it is.
    /// </summary>
    private string? _selfUnavailableIn;

    /// <summary>The <c>self</c> of a method around a class, while a default value of one of its fields is resolved.</summary>
    private SymID _hiddenSelf = SymID.Invalid;

    private const string DefaultOfField = "the default value of a field";

    public override bool Run(PassContext context)
    {
        if (context.Pkg == null || context.File == null) return false;

        _context = context;
        _package = context.Pkg;
        foreach (var statement in context.File.Hir.Body) Resolve(statement);
        if (context.File.Hir.Return != null) Resolve(context.File.Hir.Return);
        return true;
    }

    private void Resolve(Node node)
    {
        switch (node)
        {
            case FunctionDecl function when function.NamePath.Count > 1 || function.MethodName != null:
                ResolveName(function.NamePath[0], function.ID);
                RejectTypeImport(function.NamePath[0]);
                break;
            case ImportStmt import:
                foreach (var specifier in import.Specifiers) FindOverloads(specifier.Alias ?? specifier.Name, import.ID);
                break;
            case FunctionDecl { NamePath: [var name] } function:
                FindOverloads(name, function.ID);
                break;
            case LocalFunctionDecl function:
                FindOverloads(function.Name, function.ID);
                break;
            case DeclareFunctionDecl { NamePath: [var name] } function:
                FindOverloads(name, function.ID);
                break;
            case InterfaceDecl declaration:
                foreach (var extended in declaration.BaseInterfaces) ResolveName(extended, declaration.ID);
                ResolveMembers(declaration, "a 'function' member, which is called with '.'",
                    declaration.Methods.Where(method => !method.IsMethod).Select(method => (method.Body ?? [], method.ReturnStmt)));
                return;
            case ClassDecl declaration:
                ResolveClass(declaration);
                return;
            case NameExpr use:
                ResolveValue(use);
                break;
            case MethodCallExpr { IsSuper: true, Object: NameExpr receiver } call when Meanings(receiver.Name, call.ID).Count == 0:
                _context.Diag.ReportWithHelp(call.Span, DiagnosticCode.ErrSuperMethodWithoutBase,
                    _selfUnavailableIn == null ? null : $"there is no instance in {_selfUnavailableIn}; call a function of the base class by its name, such as `Base.{call.MethodName.Name}()`",
                    null, call.MethodName.Name);
                foreach (var argument in call.Arguments) Resolve(argument);
                return;
            case NewExpr creation:
                ResolveName(creation.ClassName, creation.ID);
                RejectTypeImport(creation.ClassName);
                break;
            case InstanceOfExpr { TargetType: NamedTypeRef or GenericTypeRef } test:
                ResolveName(test.ClassName, test.ID);
                RejectTypeImport(test.ClassName);
                break;
        }

        foreach (var child in NodeTree.Children(node)) Resolve(child);
        foreach (var function in NodeTree.FunctionsOf(node)) CheckDefaultValues(function);
    }

    private void ResolveClass(ClassDecl declaration)
    {
        if (declaration.BaseClass != null)
        {
            ResolveName(declaration.BaseClass, declaration.ID);
            if (!declaration.IsDeclare) RejectTypeImport(declaration.BaseClass);
        }

        foreach (var implemented in declaration.Interfaces) ResolveName(implemented, declaration.ID);

        ResolveMembers(declaration, "a static function", declaration.Methods.Where(method => method.IsStatic).Select(method => (method.Body, method.ReturnStmt)));
        foreach (var constructor in declaration.Constructors) CheckUsesOfSelf(constructor);
    }

    /// <summary>
    /// Resolves the members of a class or interface. Those with <paramref name="bodiesWithoutSelf"/>
    /// have no instance, and <paramref name="kind"/> says what they are when one uses <c>self</c>.
    /// The default value of a field has none either, as it is evaluated before there is one. That of the method the
    /// class is declared in does not count there, since the constructor that evaluates the value has its own.
    /// </summary>
    private void ResolveMembers(Decl declaration, string kind, IEnumerable<(List<Stmt> Body, ReturnStmt? Return)> bodiesWithoutSelf)
    {
        var withoutSelf = bodiesWithoutSelf.SelectMany(function => function.Return == null ? function.Body : function.Body.Append(function.Return)).ToHashSet<Node>();
        var defaults = declaration is ClassDecl classDecl ? classDecl.Fields.Select(field => field.DefaultValue).ToHashSet<Node?>() : [];
        var instanceDefaults = declaration is ClassDecl type ? type.Fields.Where(field => !field.IsStatic).Select(field => field.DefaultValue).ToHashSet<Node?>() : [];
        var enclosing = (_selfUnavailableIn, _hiddenSelf);
        foreach (var child in NodeTree.Children(declaration))
        {
            _selfUnavailableIn = withoutSelf.Contains(child) ? kind : defaults.Contains(child) ? DefaultOfField : null;
            _hiddenSelf = instanceDefaults.Contains(child) ? Lookup(new NameRef("self", child.Span), child.ID).FirstOrDefault(SymID.Invalid) : enclosing._hiddenSelf;
            Resolve(child);
        }

        (_selfUnavailableIn, _hiddenSelf) = enclosing;
        foreach (var function in NodeTree.FunctionsOf(declaration)) CheckDefaultValues(function);
    }

    /// <summary>
    /// Resolves a name used as a value. One without a declaration in scope is left for type
    /// inference, which reads it as a member of the enum expected there or reports it.
    /// </summary>
    private void ResolveValue(NameExpr use)
    {
        if (!_context.Config.ReplMode && use.Name.Name != "self" && Lookup(use.Name, use.ID).Count == 0)
        {
            use.IsUnresolved = true;
            return;
        }

        ResolveName(use.Name, use.ID);
        RejectTypeImport(use.Name);
    }

    private List<SymID> Lookup(NameRef name, NodeID place) => _package.Scopes.LookupAt(place, name.Name, _package.Syms);

    private List<SymID> Meanings(NameRef name, NodeID place)
    {
        var symbols = Lookup(name, place);
        return _hiddenSelf != SymID.Invalid && symbols.Count > 0 && symbols[0] == _hiddenSelf ? [] : symbols;
    }

    /// <summary>Points <paramref name="name"/>, written in <paramref name="place"/>, at what it means there.</summary>
    private void ResolveName(NameRef name, NodeID place)
    {
        var symbols = Meanings(name, place);
        if (symbols.Count > 0)
        {
            name.Sym = symbols[0];
            if (symbols.Count > 1) name.Overloads = symbols;
        }
        else if (_context.Config.ReplMode && (name.Name != "self" || _selfUnavailableIn == null))
        {
            name.Sym = DeclareReplGlobal(name.Name);
        }
        else if (name.Name == "self" && _selfUnavailableIn != null)
        {
            _context.Diag.ReportWithHelp(name.Span, DiagnosticCode.ErrSelfOutsideInstance,
                _hiddenSelf != SymID.Invalid ? "keep it in a local variable in front of the class"
                : _selfUnavailableIn == DefaultOfField ? "give the field its value in the constructor" : null, null, _selfUnavailableIn);
        }
        else
        {
            ReportUndeclared(_context, name, place);
        }
    }

    /// <summary>
    /// Reports a name that means nothing in <paramref name="place"/>, unless it is not written yet.
    /// If a local of that name is declared further down, the message says so.
    /// </summary>
    public static void ReportUndeclared(PassContext context, NameRef name, NodeID place)
    {
        if (name.IsMissing) return;

        if (context.Pkg!.Scopes.LocalBelow(place, name.Name, context.Pkg.Syms) is { } local)
        {
            context.Diag.ReportWithHelp(name.Span, DiagnosticCode.ErrUndeclaredSymbol,
                $"the local '{name.Name}' of line {local.Span.StartLn} can only be used after its declaration", null, name.Name);
            return;
        }

        if (name.Name == "this")
        {
            context.Diag.ReportWithHelp(name.Span, DiagnosticCode.ErrUndeclaredSymbol, "a method reaches its instance through 'self'", null, name.Name);
            return;
        }

        if (context.Config.Code.AutoImports.Count > 0 && context.File is { } file && AutomaticImports.Of(context).WithheldFrom(file.Filename, name.Name) is { } module)
        {
            context.Diag.ReportWithHelp(name.Span, DiagnosticCode.ErrUndeclaredSymbol,
                $"a module of auto_imports needs this file, so '{module}' is not imported here; import it inside of the function that uses it", null, name.Name);
            return;
        }

        if (OwnEnvironmentAt(place, context) is { } environment)
        {
            context.Diag.ReportWithHelp(name.Span, DiagnosticCode.ErrUndeclaredSymbol,
                $"Lua looks it up in the '{environment.Name}' of line {environment.Span.StartLn}; write '{environment.Name}.{name.Name}'", null, name.Name);
            return;
        }

        context.Diag.Report(name.Span, DiagnosticCode.ErrUndeclaredSymbol, name.Name);
    }

    /// <summary>The variable of the program that Lua looks up globals in at <paramref name="place"/>, if it is not the one every file has.</summary>
    private static Symbol? OwnEnvironmentAt(NodeID place, PassContext context)
    {
        if (!LuaFeatureSet.For(context.Config.Target).HasEnvironmentVariable) return null;

        var package = context.Pkg!;
        return package.Scopes.LookupAt(place, LuaEnvironment.Variable, package.Syms) is [var id, ..] && package.Syms.GetByID(id, out var symbol) && !symbol.Flags.HasFlag(SymbolFlags.External)
            ? symbol
            : null;
    }

    /// <summary>
    /// Lists the overloads of the function a declaration or import in <paramref name="place"/> names
    /// <paramref name="name"/>.
    /// </summary>
    private void FindOverloads(NameRef name, NodeID place)
    {
        var symbols = Lookup(name, place);
        if (symbols.Count > 1 && symbols.Contains(name.Sym)) name.Overloads = symbols;
    }

    /// <summary>
    /// Reports a name bound by <c>import type</c> where its value is needed at runtime.
    /// </summary>
    private void RejectTypeImport(NameRef name)
    {
        if (!_package.Syms.GetByID(name.Sym, out var symbol) || !symbol.Flags.HasFlag(SymbolFlags.TypeImport)) return;
        _context.Diag.Report(name.Span, DiagnosticCode.ErrTypeImportUsedAsValue, name.Name);
    }

    /// <summary>
    /// In REPL mode, undeclared names are treated as <c>any</c>-typed globals so each
    /// chunk can reference state set up by a previous chunk (whose locals/declarations
    /// did not survive the fresh per-input compile). Creates a synthetic
    /// <see cref="SymbolKind.Variable"/> in the package root, types it as
    /// <see cref="TypeTable.PrimAny"/>, and registers it so subsequent passes
    /// (TypeRefs / Inference / Codegen) see a normal symbol.
    /// </summary>
    private SymID DeclareReplGlobal(string name)
    {
        var symbol = _package.Syms.NewSymbol(SymbolKind.Variable, name, _package.Root, _package.Types.PrimAny.ID, NodeID.Invalid);
        _package.Scopes.DeclareSymbol(_package.Root, name, symbol, _package.Syms);
        return symbol;
    }
}
