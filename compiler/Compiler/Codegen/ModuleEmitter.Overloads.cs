using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Codegen;

internal sealed partial class ModuleEmitter
{
    private readonly Dictionary<SymID, string> _overloadVariants = [];
    private readonly Dictionary<Stmt, OverloadGroup> _overloadGroups = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// One overload a dispatcher can pick: its signature and the Lua call, written with <c>...</c>
    /// for the arguments, that reaches it.
    /// </summary>
    private sealed record OverloadBranch(FunctionType Function, bool HasSelf, string Call);

    /// <summary>
    /// The functions of one name declared in the same block, in the order they are declared, the
    /// name each is emitted under and the name of the function picking among them.
    /// </summary>
    private sealed record OverloadGroup(List<Stmt> Statements, string Dispatcher, List<string> Variants, bool IsGlobal);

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
    /// the dispatcher. Those for different sides may share their parameter types, and are numbered then.
    /// Returns <c>null</c> when the type checker did not see the functions.
    /// </summary>
    private OverloadGroup? RegisterOverloadVariants(List<Stmt> group)
    {
        var names = group.Select(statement => FunctionName(statement)!).ToList();
        var functions = names.Select(FunctionTypeOf).ToList();
        if (functions.Any(function => function == null)) return null;

        var dispatcher = EmittedName(names[0]);
        var variants = new List<string>();
        for (var i = 0; i < names.Count; i++)
        {
            var variant = OverloadSignature.VariantName(dispatcher, functions[i]!, false);
            if (variants.Contains(variant)) variant += $"_{i + 1}";
            _overloadVariants[names[i].Sym] = variant;
            _renamed[names[i].Sym] = dispatcher;
            variants.Add(variant);
        }

        return new OverloadGroup(group, dispatcher, variants, group.All(IsGlobalFunction));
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
        if (index == 0)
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
            .Select((overload, position) => new OverloadBranch(FunctionTypeOf(FunctionName(overload)!)!, false, variants[position] + "(...)"))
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
            EmitMethod($"function {current.Name}{separator}{OverloadSignature.VariantName(name, functions[i], !isStatic)}", declared[i]);

        foreach (var inherited in DefaultsOf(current, isStatic).Where(inherited => inherited.Name == name))
            EmitDefaultMethod(current, inherited, OverloadSignature.VariantName(name, inherited.Signature, !isStatic));

        var branches = OverloadSignature.VisibleOverloads(classType, name, isStatic)
            .Select(overload => new OverloadBranch(overload.Function, !isStatic, OverloadCall(overload.Owner, current, name, overload.Function, isStatic)))
            .ToList();
        EmitOverloadDispatcher($"function {current.Name}{separator}{name}", name, branches);
    }

    /// <summary>
    /// The call the dispatcher of a class makes for an overload declared by it or by a class it
    /// extends. It names the class, not the object, so a <c>super</c> call going through the
    /// dispatcher does not come back to the method it was made in: a subclass overriding the
    /// overload has a dispatcher of its own. An owner whose method is not split keeps it under the
    /// plain name, which is reached through the base class.
    /// </summary>
    private static string OverloadCall(ClassType owner, EmittedClass current, string name, FunctionType function, bool isStatic)
    {
        var arguments = isStatic ? "..." : "self, ...";
        return OverloadSignature.IsSplit(owner, name, isStatic) || current.BaseName == null
            ? $"{current.Name}.{OverloadSignature.VariantName(name, function, !isStatic)}({arguments})"
            : $"{current.BaseName}.{name}({arguments})";
    }

    /// <summary>
    /// Writes a function starting with <paramref name="header"/> that calls the first of
    /// <paramref name="branches"/> whose parameters fit the arguments it receives, testing the
    /// more specific overloads first.
    /// </summary>
    private void EmitOverloadDispatcher(string header, string name, List<OverloadBranch> branches)
    {
        var ordered = branches.OrderByDescending(Specificity).ToList();
        var arity = ordered.Max(branch => ParametersOf(branch).Count);
        var count = _gen.InternalName("__n");

        _gen.Write(header);
        WriteFunction("...", () =>
        {
            _gen.WriteStatement($"local {count} = {_gen.Global("select")}(\"#\", ...)");
            if (arity > 0) _gen.WriteStatement($"local {string.Join(", ", Enumerable.Range(0, arity).Select(ArgumentName))} = ...");

            for (var i = 0; i < ordered.Count; i++)
            {
                _gen.BeginBlock((i == 0 ? "if " : "elseif ") + BranchCondition(ordered, i, count) + " then");
                _gen.WriteStatement("return " + ordered[i].Call);
                _gen.Dedent();
            }

            _gen.WriteStatement("end");
            _gen.WriteStatement($"{_gen.Global("error")}({LuaString.Quote($"no overload of '{name}' takes these arguments")}, 2)");
        });
        _gen.EndStatement();
    }

    private string ArgumentName(int position) => _gen.InternalName($"__a{position + 1}");

    private static List<Type> ParametersOf(OverloadBranch branch) =>
        branch.Function.ParamTypes.Skip(branch.HasSelf ? 1 : 0).ToList();

    private string BranchCondition(List<OverloadBranch> branches, int index, string count)
    {
        var branch = branches[index];
        var parameters = ParametersOf(branch);
        var required = branch.Function.MinParamCount - (branch.HasSelf ? 1 : 0);
        var maximum = parameters.Count + (branch.Function.IsAsync ? 1 : 0);

        var conditions = new List<string>();
        if (branch.Function.IsVararg)
            conditions.Add($"{count} >= {required}");
        else if (required == maximum)
            conditions.Add($"{count} == {required}");
        else
            conditions.Add($"{count} >= {required} and {count} <= {maximum}");

        for (var position = 0; position < parameters.Count; position++)
        {
            var precise = branches.Where((_, other) => other != index)
                .Any(other => position < ParametersOf(other).Count && HoldsTable(ParametersOf(other)[position]));
            var argument = ArgumentName(position);
            var check = RuntimeCheck(parameters[position], argument, precise);
            if (check == null) continue;

            conditions.Add(position >= required && !check.Contains($"{argument} == nil") ? $"({argument} == nil or {check})" : check);
        }

        return string.Join(" and ", conditions);
    }

    private static bool HoldsTable(Type type) => type is UnionType union ? union.Types.Any(HoldsTable) : IsTableValue(type);

    /// <summary>
    /// How narrowly an overload's parameters match, so the dispatcher tests a subclass before the
    /// class it extends, a typed parameter before an untyped one, and an overload taking any
    /// number of arguments after all others.
    /// </summary>
    private static int Specificity(OverloadBranch branch) =>
        ParametersOf(branch).Sum(ParameterSpecificity) - (branch.Function.IsVararg ? 1000 : 0);

    private static int ParameterSpecificity(Type type) => type switch
    {
        ClassType classType => 10 + Type.ClassChainOf(classType).Count(),
        InterfaceType => 6,
        UnionType union => union.Types.Where(member => member.Kind != TypeKind.PrimitiveNil).Select(ParameterSpecificity).DefaultIfEmpty(0).Min() - 1,
        _ when type.Kind is TypeKind.PrimitiveAny or TypeKind.TypeParameter => 0,
        _ => 3,
    };
}
