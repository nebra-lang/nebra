using Nebra.IR;

namespace Nebra.Compiler.Codegen;

internal sealed partial class ModuleEmitter
{
    private readonly Dictionary<SymID, string> _overloadVariants = [];
    private readonly Dictionary<Stmt, OverloadGroup> _overloadGroups = new(ReferenceEqualityComparer.Instance);

    /// <summary>The names of the functions holding overloads, each with the name of the function picking among them.</summary>
    private readonly Dictionary<string, string> _variantNames = new(StringComparer.Ordinal);

    /// <summary>
    /// The functions of one name declared in the same block, in the order they are declared, the
    /// name each is emitted under and the name of the function picking among them. In a crowded file
    /// <paramref name="IsInTable"/> tells that they are not variables but in its table.
    /// </summary>
    private sealed record OverloadGroup(List<Stmt> Statements, string Dispatcher, List<string> Variants, bool IsGlobal, bool IsInTable);

    /// <summary>The name a plain function declaration binds; overloads share it in the source.</summary>
    private static NameRef? FunctionName(Stmt statement) => (statement is ExportStmt export ? export.Declaration : statement) switch
    {
        FunctionDecl { NamePath: [var name], MethodName: null } => name,
        LocalFunctionDecl function => function.Name,
        _ => null,
    };

    /// <summary>
    /// Finds the overloads among the statements of a block and returns them, so
    /// <see cref="ForgetOverloads"/> can end what the names of their functions mean.
    /// </summary>
    private List<OverloadGroup> PlanOverloads(List<Stmt> statements)
    {
        var groups = statements
            .Where(statement => FunctionName(statement) != null)
            .GroupBy(statement => FunctionName(statement)!.Name)
            .Where(group => group.Count() > 1)
            .Select(group => RegisterOverloadVariants(group.ToList()))
            .OfType<OverloadGroup>()
            .ToList();
        foreach (var group in groups)
        {
            foreach (var statement in group.Statements) _overloadGroups[statement] = group;
        }

        return groups;
    }

    /// <summary>Behind their block, overloads of a global function are only reached through the function picking among them.</summary>
    private void ForgetOverloads(List<OverloadGroup> groups)
    {
        foreach (var statement in groups.SelectMany(group => group.Statements)) _overloadVariants.Remove(FunctionName(statement)!.Sym);
    }

    /// <summary>
    /// Names the Lua function of every overload in <paramref name="group"/> after the first one's
    /// emitted name, which the dispatcher takes, and lets the names that refer to an overload mean
    /// the dispatcher. A name that something else has already is numbered: another overload, whose
    /// parameter types may read the same, or a variable of the file. Returns <c>null</c> when the
    /// type checker did not see the functions.
    /// </summary>
    private OverloadGroup? RegisterOverloadVariants(List<Stmt> group)
    {
        var names = group.Select(statement => FunctionName(statement)!).ToList();
        var functions = names.Select(FunctionTypeOf).ToList();
        if (functions.Any(function => function == null)) return null;

        var isGlobal = group.All(IsGlobalFunction);
        var isInTable = _table.HoldsGenerated && _blockDepth == 0;
        var dispatcher = EmittedName(names[0]);
        if (_table.Contains(names[0])) dispatcher = dispatcher[(TableName.Length + 1)..];
        var emittedDispatcher = isInTable && !isGlobal ? Generated(dispatcher) : dispatcher;
        var variants = new List<string>();
        for (var i = 0; i < names.Count; i++)
        {
            var name = OverloadSignature.VariantName(dispatcher, functions[i]!, false);
            var variant = name;
            for (var number = 2; IsTaken(variant); number++) variant = $"{name}_{number}";
            _variantNames[variant] = dispatcher;
            _overloadVariants[names[i].Sym] = isInTable ? Generated(variant) : variant;
            _renamed[names[i].Sym] = emittedDispatcher;
            variants.Add(variant);
        }

        return new OverloadGroup(group, emittedDispatcher, isInTable ? variants.ConvertAll(Generated) : variants, isGlobal, isInTable);

        bool IsTaken(string name) => variants.Contains(name) || _gen.IsUserName(name) || _variantNames.GetValueOrDefault(name, dispatcher) != dispatcher;
    }

    private FunctionType? FunctionTypeOf(NameRef name) =>
        pkg.Syms.GetByID(name.Sym, out var symbol) && ctx.Types.GetByID(symbol.Type, out var type) ? type as FunctionType : null;

    /// <summary>
    /// Writes one overload under its own name. The first one also declares the names of all, so
    /// they can call each other, and is followed by the dispatcher, which picks an overload by the
    /// arguments it receives.
    /// </summary>
    private void EmitOverload(Stmt statement, OverloadGroup group)
    {
        var index = group.Statements.IndexOf(statement);
        var variants = group.Variants;
        if (index == 0 && !group.IsInTable)
        {
            var names = group.IsGlobal ? variants : [.. variants, group.Dispatcher];
            var isMentioned = group.Statements.Any(overload => _mentioned.Contains(FunctionName(overload)!.Sym));
            if (isMentioned) _declaredFirst.AddRange(names);
            else _gen.WriteStatement("local " + string.Join(", ", names));
        }

        _gen.MarkSourceLine(statement.Span.StartLn);
        var (parameters, body, returnStatement, isAsync) = (statement is ExportStmt export ? export.Declaration : statement) switch
        {
            FunctionDecl function => (function.Parameters, function.Body, function.ReturnStmt, function.IsAsync),
            LocalFunctionDecl function => (function.Parameters, function.Body, function.ReturnStmt, function.IsAsync),
            var other => throw new InvalidOperationException($"Unexpected overload declaration: {other.GetType().Name}"),
        };
        EmitFunction("function " + variants[index], parameters, body, returnStatement, isAsync);
        if (index > 0) return;

        var branches = group.Statements
            .Select((overload, position) => new OverloadBranch(FunctionTypeOf(FunctionName(overload)!)!, false, variants[position], ""))
            .ToList();
        EmitOverloadDispatcher("function " + group.Dispatcher, FunctionName(statement)!.Name, branches);
    }

    /// <summary>
    /// Writes the instance or static method <paramref name="name"/> of a class whose overloads are
    /// split: each overload the class declares or takes over from an interface under its variant
    /// name, then a dispatcher under the plain name covering every overload visible on the class,
    /// inherited ones included.
    /// </summary>
    private void EmitSplitMethods(EmittedClass current, ClassType classType, string name, bool isStatic)
    {
        var separator = isStatic ? "." : ":";
        var functions = isStatic ? classType.StaticMethodOverloads[name] : classType.MethodOverloads[name];
        var declared = current.Declaration.Methods.Where(method => method.IsStatic == isStatic && method.Name.Name == name).ToList();
        for (var i = 0; i < declared.Count; i++)
            EmitMethod($"function {current.Name}{separator}{OverloadNames.Of(classType, name, i, isStatic)}", declared[i]);

        foreach (var inherited in DefaultsOf(current, isStatic).Where(inherited => inherited.Name == name))
            EmitDefaultMethod(current, inherited, OverloadNames.Of(classType, name, functions.LastIndexOf(inherited.Signature), isStatic)!);

        var branches = OverloadSignature.VisibleOverloads(classType, name, isStatic)
            .Select(overload => new OverloadBranch(overload.Function, !isStatic, FunctionOf(overload, current, name), isStatic ? "" : "self, "))
            .ToList();
        EmitOverloadDispatcher($"function {current.Name}{separator}{name}", name, branches);
    }

    /// <summary>
    /// The Lua function the dispatcher of a class calls for an overload declared by it or by a class
    /// it extends. It names the class, not the object, so a <c>super</c> call going through the
    /// dispatcher does not come back to the method it was made in: a subclass overriding the
    /// overload has a dispatcher of its own. One that has the plain name is reached through
    /// the base class.
    /// </summary>
    private static string FunctionOf(VisibleOverload overload, EmittedClass current, string name) =>
        overload.LuaName != null ? $"{current.Name}.{overload.LuaName}" : $"{current.BaseName}.{name}";

}
