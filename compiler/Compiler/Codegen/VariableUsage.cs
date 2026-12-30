using Nebra.IR;

namespace Nebra.Compiler.Codegen;

/// <summary>
/// How a file uses its variables: which ones it declares, reads and assigns, and which ones more
/// than one function reaches, so a call may change them.
/// </summary>
public sealed class VariableUsage
{
    private readonly PackageContext _package;
    private readonly HashSet<SymID> _assigned = [];
    private readonly HashSet<SymID> _shared = [];
    private readonly Dictionary<SymID, Node> _functions = new();

    public VariableUsage(PackageContext package, IRScript script)
    {
        _package = package;
        foreach (var statement in script.Body) Visit(statement, script);
        if (script.Return != null) Visit(script.Return, script);
    }

    /// <summary>How <paramref name="method"/>, which stands in a file of <paramref name="package"/>, uses the variables of its own.</summary>
    public VariableUsage(PackageContext package, InterfaceMethodNode method)
    {
        _package = package;
        var nodes = NodeTree.Children(method);
        foreach (var node in nodes) Visit(node, nodes[0]);
    }

    /// <summary>The names the file binds to something, whatever scope they are bound in.</summary>
    public List<NameRef> Declared { get; } = [];

    /// <summary>The classes the file writes the Lua of, also those inside of functions.</summary>
    public List<ClassDecl> Classes { get; } = [];

    /// <summary>The classes and enums whose tables a type test compares with while running.</summary>
    public List<NameRef> TestedTypes { get; } = [];

    /// <summary>The enums declared for tables of the host that the file reads members of by their name alone.</summary>
    public HashSet<EnumType> HostEnums { get; } = [];

    /// <summary>Whether an expression of the file refers to the variable.</summary>
    public bool IsUsed(NameRef name) => name.Sym == SymID.Invalid || _functions.ContainsKey(name.Sym);

    /// <summary>Whether the variable keeps the value it was declared with.</summary>
    public bool IsConstant(NameRef name)
    {
        if (!_package.Syms.GetByID(name.Sym, out var symbol)) return false;
        if (_assigned.Contains(name.Sym)) return false;
        if (symbol.Kind == SymbolKind.Variable && symbol.Flags.HasFlag(SymbolFlags.Static)) return false;
        return !IsGlobalVariable(symbol);
    }

    /// <summary>Whether a call may read or change the variable.</summary>
    public bool IsShared(NameRef name)
    {
        return !_package.Syms.GetByID(name.Sym, out var symbol)
            || _shared.Contains(name.Sym)
            || symbol.Flags.HasFlag(SymbolFlags.Static)
            || IsGlobalVariable(symbol);
    }

    /// <summary>Whether the variable is assigned after its declaration.</summary>
    public bool IsAssigned(SymID variable) => _assigned.Contains(variable);

    /// <summary>Whether a call may change the variable: another function or file assigns it, or could.</summary>
    public bool ChangesInCalls(SymID variable)
    {
        if (!_package.Syms.GetByID(variable, out var symbol)) return true;
        if (symbol.Kind != SymbolKind.Variable) return false;
        return symbol.ImportedFrom != SymID.Invalid
            || _assigned.Contains(variable) && _shared.Contains(variable)
            || symbol.Flags.HasFlag(SymbolFlags.Static)
            || IsGlobalVariable(symbol);
    }

    /// <summary>
    /// Whether <paramref name="symbol"/> is a global other files may assign as well, which a
    /// declared function, class or module such as <c>print</c> or <c>math</c> is not taken for.
    /// </summary>
    private bool IsGlobalVariable(Symbol symbol)
    {
        return symbol.Flags.HasFlag(SymbolFlags.External)
            && symbol.Kind == SymbolKind.Variable
            && _package.Types.GetByID(symbol.Type, out var type)
            && type is not (FunctionType or StructType or ClassType or InterfaceType);
    }

    private void Visit(Node node, Node function)
    {
        Declared.AddRange(NamesBoundBy(node));
        switch (node)
        {
            case ClassDecl { IsDeclare: false } declaration:
                Classes.Add(declaration);
                break;
            case TypeCheckExpr check:
                AddTestedTypes(check.TargetType);
                break;
            case InstanceOfExpr test:
                AddTestedTypes(test.TargetType);
                break;
            case MatchStmt match:
                foreach (var arm in match.Arms) AddTestedTypes(arm.Pattern.TypeRef);
                break;
            case MatchExpr match:
                foreach (var arm in match.Arms) AddTestedTypes(arm.Pattern.TypeRef);
                break;
            case NameExpr name:
                NoteUse(name.Name, function);
                if (name is { Enum: { IsDeclared: true } enumeration, EnumMember: not null }) HostEnums.Add(enumeration);
                break;
            case AssignStmt assignment:
                foreach (var target in assignment.Targets.OfType<NameExpr>()) _assigned.Add(target.Name.Sym);
                break;
            case IncDecExpr { Target: NameExpr target }:
                _assigned.Add(target.Name.Sym);
                break;
            case FunctionDecl { NamePath: [var name, ..] } declaration:
                NoteUse(name, function);
                if (declaration.NamePath.Count == 1 && declaration.MethodName == null
                    && _package.Syms.GetByID(name.Sym, out var symbol) && symbol.DeclaringNode != node.ID)
                    _assigned.Add(name.Sym);
                break;
        }

        var owner = IsFunction(node) ? node : function;
        foreach (var child in NodeTree.Children(node)) Visit(child, owner);
    }

    private void AddTestedTypes(TypeRef? tested)
    {
        switch (tested)
        {
            case NamedTypeRef named:
                TestedTypes.Add(named.Name);
                break;
            case GenericTypeRef generic:
                TestedTypes.Add(generic.Name);
                break;
            case NullableTypeRef nullable:
                AddTestedTypes(nullable.InnerType);
                break;
            case UnionTypeRef union:
                foreach (var member in union.Types) AddTestedTypes(member);
                break;
        }
    }

    private void NoteUse(NameRef name, Node function)
    {
        if (name.Sym == SymID.Invalid) return;
        if (!_functions.TryAdd(name.Sym, function) && !ReferenceEquals(_functions[name.Sym], function)) _shared.Add(name.Sym);
    }

    /// <summary>The names <paramref name="node"/> itself binds, without those of the nodes beneath it.</summary>
    public static IEnumerable<NameRef> NamesBoundBy(Node node) => node switch
    {
        Parameter parameter => [parameter.Name],
        LocalDecl local => local.Variables.Select(variable => variable.Name),
        LocalFunctionDecl function => [function.Name],
        FunctionDecl { NamePath: [var name], MethodName: null } => [name],
        NumericForStmt loop => [loop.VarName],
        GenericForStmt loop => loop.VarNames,
        TryStmt { Catch.Name: { } name } => [name],
        MatchStmt match => match.Arms.Select(arm => arm.Pattern?.Binding).OfType<NameRef>(),
        MatchExpr match => match.Arms.Select(arm => arm.Pattern?.Binding).OfType<NameRef>(),
        ImportStmt import => import.Specifiers.Select(specifier => specifier.Alias ?? specifier.Name)
            .Concat(import.Alias != null ? [import.Alias] : []),
        EnumDecl { IsDeclare: false } enumeration => [enumeration.Name],
        ClassDecl { IsDeclare: false } declaration => [declaration.Name],
        _ => [],
    };

    /// <summary>The names <paramref name="node"/> itself refers to, without those of the nodes beneath it.</summary>
    public static IEnumerable<NameRef> NamesUsedBy(Node node) => node switch
    {
        NameExpr name => [name.Name],
        FunctionDecl { NamePath: [var name, ..] } => [name],
        NewExpr creation => [creation.ClassName],
        InstanceOfExpr test => [test.ClassName],
        _ => [],
    };

    /// <summary>
    /// Whether the code beneath <paramref name="node"/> runs in a function of its own. The members
    /// of a class count as one, which only makes the variables around the class shared.
    /// </summary>
    public static bool IsFunction(Node node) =>
        node is FunctionDefExpr or FunctionDecl or LocalFunctionDecl or ClassDecl or InterfaceDecl or ExtendDecl;

    /// <summary>
    /// <paramref name="node"/> and every node beneath it that runs as part of the same function.
    /// </summary>
    public static IEnumerable<Node> OwnNodes(Node node)
    {
        yield return node;
        if (IsFunction(node)) yield break;

        foreach (var child in NodeTree.Children(node))
        {
            foreach (var nested in OwnNodes(child)) yield return nested;
        }
    }

    /// <summary>Whether <paramref name="node"/> reads the <c>...</c> of the function it is in.</summary>
    public static bool UsesVarargs(Node node) => OwnNodes(node).Any(nested => nested is VarargExpr);

    public static bool UsesVarargs(IEnumerable<Node> nodes) => nodes.Any(UsesVarargs);
}
