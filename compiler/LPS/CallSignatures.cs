using Nebra.Doc;
using Nebra.IR;
using NebraSymbolKind = Nebra.IR.SymbolKind;
using NebraType = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>
/// One of the signatures a call can have: the function, the name it is called by, its
/// documentation, and whether its first parameter is the value the method is called on, which no
/// argument is written for.
/// </summary>
public sealed record CallSignature(FunctionType Function, string Name, DocComment? Doc, bool TakesReceiver)
{
    /// <summary>The name the function is declared under, or null when it is a value without a declaration of its own.</summary>
    public NameRef? Declaration { get; init; }

    /// <summary>The parameters as they are declared.</summary>
    public List<Parameter>? DeclaredParameters { get; init; }

    /// <summary>The symbol of the function, or null for a method.</summary>
    public Symbol? Symbol { get; init; }

    /// <summary>The type declaring the method, or null for a function.</summary>
    public NebraType? Owner { get; init; }

    /// <summary>Whether an <c>extend</c> adds the method to <see cref="Owner"/>.</summary>
    public bool IsExtension { get; init; }

    /// <summary>The type parameters a call fills in: those of the function, or those of the class it creates an object of.</summary>
    public IReadOnlyList<TypeParameterType> TypeParameters { get; init; } = Function.TypeParams;

    /// <summary>The class a constructor creates an object of, which may inherit the constructor from <see cref="Owner"/>; null for every other function.</summary>
    public ClassType? Created { get; init; }

    /// <summary>The indexes of the parameters arguments are written for.</summary>
    public IEnumerable<int> Parameters => Enumerable.Range(0, Function.ParamTypes.Count).Skip(TakesReceiver ? 1 : 0);

    /// <summary>How many arguments a call has to have: up to the last parameter without a default value.</summary>
    public int RequiredArguments => Parameters.Reverse().SkipWhile(Function.DefaultParams.Contains).Count();

    /// <summary>The type of the argument <paramref name="index"/>, or null when the function takes no such argument.</summary>
    public NebraType? ArgumentType(int index)
    {
        var parameter = index + (TakesReceiver ? 1 : 0);
        if (parameter < Function.ParamTypes.Count) return Function.ParamTypes[parameter];
        return Function.IsVararg ? Function.VarargType : null;
    }
}

/// <summary>Finds the signatures of what a call calls: a function with its overloads, a method, a constructor.</summary>
public static class CallSignatures
{
    /// <summary>
    /// The innermost call <paramref name="placeholder"/> stands in an argument of, or null when it
    /// stands in none.
    /// </summary>
    public static Expr? CallAround(AnalysisResult result, WrittenName placeholder)
    {
        var (line, col) = (placeholder.Name.Span.StartLn, placeholder.Name.Span.StartCol);
        return NodeTree.Index(result.Hir).Values
            .OfType<Expr>()
            .Where(call => ArgumentsOf(call).Any(argument => SourceRegions.Contains(argument.Span, line, col)))
            .MinBy(call => (call.Span.EndLn - call.Span.StartLn, call.Span.EndCol - call.Span.StartCol));
    }

    public static IReadOnlyList<Expr> ArgumentsOf(Expr call)
    {
        return call switch
        {
            FunctionCallExpr function => function.Arguments,
            MethodCallExpr method => method.Arguments,
            NewExpr creation => creation.Arguments,
            SuperCallExpr super => super.Arguments,
            _ => [],
        };
    }

    /// <summary>The signatures <paramref name="call"/> can have, in the order they are declared in.</summary>
    public static IReadOnlyList<CallSignature> Of(AnalysisResult result, Expr call)
    {
        var names = result.Snapshot.Names;
        var signatures = call switch
        {
            NewExpr creation => Constructors(result, NebraType.ClassOf(names.TypeOf(creation.ClassName.Sym)), creation.ClassName.Name),
            SuperCallExpr => Constructors(result, MemberCompletion.ClassAround(result, call.Span.StartLn, call.Span.StartCol)?.BaseClass, "super"),
            MethodCallExpr method => OfMethod(result, new WrittenName(method.MethodName, WrittenRole.MemberAccess, method)),
            FunctionCallExpr function => OfCallee(result, function.Callee),
            _ => [],
        };
        return signatures.DistinctBy(signature => signature.Function.ID).ToList();
    }

    /// <summary>
    /// The signature that fits the argument <paramref name="index"/> being written behind
    /// <paramref name="written"/>, the arguments before it; the first one when none does.
    /// </summary>
    public static int Fitting(AnalysisResult result, IReadOnlyList<CallSignature> signatures, IReadOnlyList<Expr> written, int index)
    {
        var fitting = signatures.Select((signature, position) => (signature, position))
            .Where(candidate => candidate.signature.ArgumentType(index) != null || index == 0 && !candidate.signature.Parameters.Any())
            .ToList();
        var matching = fitting.Find(candidate => written.Take(index).Select((argument, position) => Accepts(result, candidate.signature, argument, position)).All(accepts => accepts));
        return matching.signature != null ? matching.position : fitting.Count > 0 ? fitting[0].position : 0;
    }

    /// <summary>
    /// The one function <paramref name="written"/> stands for: the one it declares, or the one the
    /// call it is the name of runs. Null for a name that stands for no function or for several.
    /// </summary>
    public static CallSignature? At(AnalysisResult result, WrittenName written)
    {
        return written switch
        {
            { Role: WrittenRole.Use, Owner: NameExpr { Called: { } called } name } => Matching(OfCallee(result, name).ToList(), called),
            { Role: WrittenRole.MemberAccess or WrittenRole.FunctionPath } when OfTable(result, written) is { } function => function,
            { Role: WrittenRole.MemberAccess, Owner: DotAccessExpr { Called: { } called } access } => Matching(OfCallee(result, access).ToList(), called),
            { Role: WrittenRole.MemberAccess, Owner: MethodCallExpr { Called: { } called } call } => Matching(Of(result, call), called),
            { Role: WrittenRole.Use, Owner: NewExpr { Called: { } called } creation } => Matching(Of(result, creation), called),
            { Role: WrittenRole.MemberDeclaration, Owner: ClassDecl or InterfaceDecl } when result.Snapshot.Names.ReceiverOf(result, written) is { } owner =>
                DeclaredIn(result.Snapshot.Names, owner, written.Name.Name).FirstOrDefault(signature => ReferenceEquals(signature.Declaration, written.Name)),
            _ => null,
        };
    }

    /// <summary>The signature <paramref name="call"/> is a call of, or the one its arguments fit best when it is wrong; null when nothing is known about what it calls.</summary>
    public static CallSignature? Called(AnalysisResult result, Expr call)
    {
        var signatures = Of(result, call);
        if (signatures.Count <= 1) return signatures.FirstOrDefault();
        if (CalledFunction(call) is { } called && Matching(signatures, called) is { } picked) return picked;

        var arguments = ArgumentsOf(call);
        return signatures.FirstOrDefault(signature => signature.RequiredArguments <= arguments.Count
                && arguments.Select((argument, index) => Accepts(result, signature, argument, index)).All(accepts => accepts))
            ?? signatures[Fitting(result, signatures, arguments, Math.Max(arguments.Count - 1, 0))];
    }

    /// <summary>The function the compiler found <paramref name="call"/> to run, or null when it did not find one.</summary>
    private static FunctionType? CalledFunction(Expr call)
    {
        return call switch
        {
            FunctionCallExpr { Callee: NameExpr name } => name.Called,
            FunctionCallExpr { Callee: DotAccessExpr access } => access.Called,
            MethodCallExpr method => method.Called,
            NewExpr creation => creation.Called,
            SuperCallExpr super => super.Called,
            _ => null,
        };
    }

    /// <summary>
    /// The one of <paramref name="signatures"/> that is <paramref name="called"/>. A method of an
    /// interface called on a class and a constructor taken as a function have a type of their own,
    /// which only the parameters connect to the declared one.
    /// </summary>
    private static CallSignature? Matching(IReadOnlyList<CallSignature> signatures, FunctionType called)
    {
        if (signatures.Count <= 1) return signatures.FirstOrDefault();
        return signatures.FirstOrDefault(signature => signature.Function.ID == called.ID)
            ?? signatures.FirstOrDefault(signature => ParametersOf(signature.Function) == ParametersOf(called));
    }

    private static string ParametersOf(FunctionType function) => OverloadSignature.Suffix(function, function.ParamNames is ["self", ..]);

    private static bool Accepts(AnalysisResult result, CallSignature signature, Expr argument, int index)
    {
        if (signature.ArgumentType(index) is not { } expected) return false;
        return result.Snapshot.Names.TypeOf(result, argument) is not { } type || type.Kind == TypeKind.PrimitiveAny || ExpectedTypeAtCursor.Fits(type, expected);
    }

    private static IEnumerable<CallSignature> OfMethod(AnalysisResult result, WrittenName method)
    {
        if (OfTable(result, method) is { } added)
        {
            var isMethod = result.Snapshot.Names.TableFunction(added.Declaration!)?.MethodName != null;
            return [added with { Name = method.Name.Name, TakesReceiver = !isMethod }];
        }

        if (method.Owner is MethodCallExpr { Extension: { Signature: { } extended } extension }) return [OfExtension(extension, extended) with { TakesReceiver = extended.ParamNames is ["self", ..] }];

        return result.Snapshot.Names.ReceiverOf(result, method) is { } receiver
            ? Methods(result, receiver, method.Name.Name, isStatic: false).Select(signature => signature with { TakesReceiver = signature.TakesReceiver || signature.Function.ParamNames is ["self", ..] })
            : [];
    }

    private static IEnumerable<CallSignature> OfCallee(AnalysisResult result, Expr callee)
    {
        var names = result.Snapshot.Names;
        var member = callee as DotAccessExpr;
        var symbol = callee switch
        {
            NameExpr name => name.Name.Sym,
            DotAccessExpr access when names.ModuleBehind(result, access.Object) is { } module => names.ExportsOf(module).GetValueOrDefault(access.FieldName.Name, SymID.Invalid),
            _ => SymID.Invalid,
        };
        if (symbol != SymID.Invalid) return Functions(result, result.Snapshot.Origin(symbol));

        if (member == null || names.ReceiverOf(result, new WrittenName(member.FieldName, WrittenRole.MemberAccess, member)) is not { } receiver)
        {
            return names.TypeOf(result, callee) is FunctionType value ? [new CallSignature(value, "function", null, false)] : [];
        }

        var isType = names.IsTypeName(result, member.Object);
        var methods = Methods(result, receiver, member.FieldName.Name, isType).Select(signature => signature with { TakesReceiver = false }).ToList();
        if (methods.Count == 0 && isType && member.FieldName.Name == "new") methods = Constructors(result, NebraType.ClassOf(receiver), "new").ToList();
        if (methods.Count > 0) return methods;

        if (OfTable(result, new WrittenName(member.FieldName, WrittenRole.MemberAccess, member)) is { } added) return [added with { Name = member.FieldName.Name }];
        return names.TypeOf(result, callee) is FunctionType function ? [new CallSignature(function, member.FieldName.Name, null, false)] : [];
    }

    /// <summary>The function a statement such as <c>function game.start()</c> adds to a table, where <paramref name="written"/> names it or null.</summary>
    private static CallSignature? OfTable(AnalysisResult result, WrittenName written)
    {
        var names = result.Snapshot.Names;
        var function = written.Role == WrittenRole.FunctionPath
            ? names.TableFunction(written.Name)
            : names.TargetsOf(result, written).SelectMany(names.DeclarationsOf).Select(names.TableFunction).OfType<FunctionDecl>().LastOrDefault();
        if (function?.Signature is not { } signature) return null;

        var table = string.Join('.', function.NamePath.Select(part => part.Name));
        return new CallSignature(signature, function.MethodName == null ? table : $"{table}:{function.MethodName.Name}", function.Doc, false)
        {
            Declaration = function.MethodName ?? function.NamePath[^1],
            DeclaredParameters = function.Parameters,
        };
    }

    /// <summary>The functions declared under the name of the symbol <paramref name="id"/> in its scope, or the function a variable holds.</summary>
    public static IEnumerable<CallSignature> Functions(AnalysisResult result, SymID id)
    {
        if (!result.Snapshot.TryGetSymbol(id, out var symbol)) return [];

        var overloads = symbol.Kind == NebraSymbolKind.Function
            ? result.Snapshot.Names.FunctionsBeside(symbol).Select(overload => overload.ID)
            : [id];
        return overloads.Select(overload => Function(result, overload)).OfType<CallSignature>();
    }

    private static CallSignature? Function(AnalysisResult result, SymID id)
    {
        var snapshot = result.Snapshot;
        if (!snapshot.TryGetSymbol(id, out var symbol) || snapshot.Names.TypeOf(id) is not FunctionType function) return null;

        var node = snapshot.TryGetDeclaration(symbol.DeclaringNode, out var declaration) ? declaration : null;
        return new CallSignature(function, symbol.Name, (node as Decl)?.Doc, false)
        {
            Symbol = symbol,
            Declaration = node == null ? null : NodeFinder.DeclaredName(node, symbol.Name),
            DeclaredParameters = node switch
            {
                FunctionDecl declared => declared.Parameters,
                LocalFunctionDecl declared => declared.Parameters,
                DeclareFunctionDecl declared => declared.Parameters,
                _ => null,
            },
        };
    }

    private static IEnumerable<CallSignature> Constructors(AnalysisResult result, ClassType? classType, string name)
    {
        for (var current = classType; current != null; current = current.BaseClass)
        {
            if (current.ConstructorOverloads.Count == 0) continue;

            var declared = (result.Snapshot.Names.DeclarationOf(current) as ClassDecl)?.Constructors ?? [];
            var owner = current;
            var created = name == "super" ? null : classType;
            IReadOnlyList<TypeParameterType> parameters = classType is { GenericDefinition: null } ? classType.TypeParams : [];
            return current.ConstructorOverloads.Select((constructor, index) => declared.ElementAtOrDefault(index) is { } node
                ? new CallSignature(constructor, name, node.Doc, false) { Declaration = node.Name, DeclaredParameters = node.Parameters, Owner = owner, Created = created, TypeParameters = parameters }
                : new CallSignature(constructor, name, null, false) { Owner = owner, Created = created, TypeParameters = parameters });
        }

        return [];
    }

    private static IEnumerable<CallSignature> Methods(AnalysisResult result, NebraType receiver, string name, bool isStatic)
    {
        var types = result.Types;
        return receiver switch
        {
            UnionType union => FirstOf(Extensions(result, union, name), union.Types.Where(member => member.Kind != TypeKind.PrimitiveNil).SelectMany(member => Methods(result, member, name, isStatic))),
            LiteralType literal => FirstOf(Extensions(result, literal, name), Methods(result, literal.BaseType, name, isStatic)),
            TypeParameterType parameter when types.GetByID(parameter.ExtendsBound ?? parameter.ImplementsBounds.FirstOrDefault(TypID.Invalid), out var bound) => Methods(result, bound, name, isStatic),
            ClassTableType table => Methods(result, table.Class, name, isStatic: true),
            ClassType classType when isStatic => ClassesOf(classType).SelectMany(current => Declared(result.Snapshot.Names, current, name, isStatic: true)),
            ClassType classType => FirstOf(
                OverloadSignature.VisibleOverloads(classType, name, isStatic: false).SelectMany(overload => Declared(result.Snapshot.Names, overload.Owner, name, isStatic: false).Where(declared => ReferenceEquals(declared.Function, overload.Function))),
                InterfaceMethods(result, NebraType.ImplementedInterfaces(classType), name),
                Extensions(result, classType, name)),
            InterfaceType interfaceType => FirstOf(
                InterfaceMethods(result, NebraType.BaseInterfacesOf(interfaceType).Prepend(interfaceType), name),
                Extensions(result, interfaceType, name)),
            StructType structType => structType.Fields.Where(field => field.Name.Name == name).Where(field => field.Type is FunctionType)
                .Select(field => new CallSignature((FunctionType)field.Type, name, null, false) { Owner = structType }),
            _ => FirstOf(Extensions(result, receiver, name), LibraryMethods(result, receiver, name)),
        };
    }

    /// <summary>The functions of the string library as methods of a string, which is their first argument.</summary>
    private static IEnumerable<CallSignature> LibraryMethods(AnalysisResult result, NebraType receiver, string name)
    {
        return NebraType.MethodLibraryOf(receiver) is { } library
            ? Methods(result, library, name, isStatic: false).Select(signature => signature with { TakesReceiver = true })
            : [];
    }

    private static IEnumerable<CallSignature> InterfaceMethods(AnalysisResult result, IEnumerable<InterfaceType> interfaces, string name)
    {
        return interfaces.SelectMany(current => Declared(result.Snapshot.Names, current, name, isStatic: false));
    }

    private static IEnumerable<CallSignature> Extensions(AnalysisResult result, NebraType receiver, string name)
    {
        return TypeExtensions.Find(receiver, name, result.Types) is { Signature: { } signature } method ? [OfExtension(method, signature)] : [];
    }

    private static CallSignature OfExtension(ExtensionMethodNode method, FunctionType signature) =>
        new(signature, method.Name.Name, method.Doc, false) { Declaration = method.Name, DeclaredParameters = method.Parameters, Owner = method.Target, IsExtension = true };

    /// <summary>Every overload of the method <paramref name="name"/> a value of type <paramref name="receiver"/> has, inherited and static ones included.</summary>
    public static IEnumerable<CallSignature> OfMember(AnalysisResult result, NebraType receiver, string name)
    {
        return Methods(result, receiver, name, isStatic: false).Concat(receiver is ClassType ? Methods(result, receiver, name, isStatic: true) : []);
    }

    /// <summary>Every method <paramref name="owner"/> declares as <paramref name="name"/>, static ones included.</summary>
    public static IEnumerable<CallSignature> DeclaredIn(NameResolver names, NebraType owner, string name)
    {
        return Declared(names, owner, name, isStatic: false).Concat(Declared(names, owner, name, isStatic: true));
    }

    /// <summary>
    /// The methods of <paramref name="ancestors"/> the one <paramref name="owner"/> declares as
    /// <paramref name="declaration"/> takes the place of. It is the one with the same parameters; one
    /// that no overload has the parameters of is taken by every overload that can be called alike.
    /// </summary>
    public static IEnumerable<CallSignature> Replaced(NameResolver names, NebraType owner, IEnumerable<NebraType> ancestors, NameRef declaration)
    {
        foreach (var isStatic in new[] { false, true })
        {
            var overloads = Declared(names, owner, declaration.Name, isStatic).ToList();
            if (overloads.Find(overload => ReferenceEquals(overload.Declaration, declaration)) is not { } method) continue;

            return ancestors
                .SelectMany(ancestor => Declared(names, ancestor, declaration.Name, isStatic).Concat(isStatic ? Functions(ancestor) : []))
                .Where(inherited => overloads.Exists(overload => HasParametersOf(overload, inherited)) ? HasParametersOf(method, inherited) : TakesArgumentsOf(method, inherited))
                .DistinctBy(inherited => inherited.Declaration);
        }

        return [];

        IEnumerable<CallSignature> Functions(NebraType ancestor) => ancestor is InterfaceType contract && contract.IsFunctionMember(declaration.Name)
            ? Declared(names, contract, declaration.Name, isStatic: false)
            : [];
    }

    private static bool HasParametersOf(CallSignature method, CallSignature inherited) => ParametersOf(method.Function) == ParametersOf(inherited.Function);

    private static bool TakesArgumentsOf(CallSignature method, CallSignature inherited)
    {
        var (taken, passed) = (WithoutSelf(method.Function), WithoutSelf(inherited.Function));
        return taken.IsVararg || taken.MinParamCount <= passed.ParamTypes.Count && passed.ParamTypes.Count <= taken.ParamTypes.Count;
    }

    private static FunctionType WithoutSelf(FunctionType function) => function.ParamNames is ["self", ..] ? function.WithoutReceiver() : function;

    /// <summary>
    /// The overloads <paramref name="owner"/> has of the method <paramref name="name"/>, in the order
    /// they are declared in, followed by those a class takes over from its interfaces.
    /// </summary>
    private static IEnumerable<CallSignature> Declared(NameResolver names, NebraType owner, string name, bool isStatic)
    {
        switch (owner)
        {
            case ClassType classType:
                var definition = (ClassType)NameResolver.Definition(classType);
                var methods = (names.DeclarationOf(classType) as ClassDecl)?.Methods.Where(method => method.Name.Name == name && method.IsStatic == isStatic) ?? [];
                var defaults = definition.InheritedDefaults.Where(inherited => inherited.Name == name && inherited.IsStatic == isStatic);
                var declared = methods.Select(method => (method.Name, method.Parameters, method.Doc, Owner: (NebraType)classType))
                    .Concat(defaults.Select(inherited => (inherited.Method.Name, inherited.Method.Parameters, inherited.Method.Doc, Owner: (NebraType)inherited.Contract)));
                return Paired((isStatic ? classType.StaticMethodOverloads : classType.MethodOverloads).GetValueOrDefault(name) ?? [], declared.ToList());
            case InterfaceType interfaceType when !isStatic:
                var nodes = ((InterfaceType)NameResolver.Definition(interfaceType)).MethodOverloadNodes.GetValueOrDefault(name) ?? [];
                var overloads = interfaceType.MethodOverloads.GetValueOrDefault(name) ?? (interfaceType.Methods.TryGetValue(name, out var single) ? [single] : []);
                return Paired(overloads, nodes.Select(method => (method.Name, method.Parameters, method.Doc, Owner: (NebraType)interfaceType)).ToList());
            default:
                return [];
        }

        IEnumerable<CallSignature> Paired(List<FunctionType> functions, List<(NameRef Name, List<Parameter> Parameters, DocComment? Doc, NebraType Owner)> nodes)
        {
            return functions.Select((function, index) => index < nodes.Count
                ? new CallSignature(function, name, nodes[index].Doc, false) { Declaration = nodes[index].Name, DeclaredParameters = nodes[index].Parameters, Owner = nodes[index].Owner }
                : new CallSignature(function, name, null, false) { Owner = owner });
        }
    }

    private static IEnumerable<CallSignature> FirstOf(params IEnumerable<CallSignature>[] sources)
    {
        return sources.Select(source => source.ToList()).FirstOrDefault(signatures => signatures.Count > 0) ?? [];
    }

    private static IEnumerable<ClassType> ClassesOf(ClassType classType)
    {
        for (var current = classType; current != null; current = current.BaseClass) yield return current;
    }
}
