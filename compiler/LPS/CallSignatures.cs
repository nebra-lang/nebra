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
            NewExpr creation => Constructors(result, names.TypeOf(creation.ClassName.Sym) as ClassType, creation.ClassName.Name),
            SuperCallExpr => Constructors(result, MemberCompletion.ClassAround(result, call.Span.StartLn, call.Span.StartCol)?.BaseClass, "super"),
            MethodCallExpr method => names.ReceiverOf(result, new WrittenName(method.MethodName, WrittenRole.MemberAccess, method)) is { } receiver
                ? Methods(result, receiver, method.MethodName.Name, isStatic: false).Select(signature => signature with { TakesReceiver = signature.TakesReceiver || signature.Function.ParamNames is ["self", ..] })
                : [],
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

    /// <summary>The signature <paramref name="call"/> is a call of, judged by its arguments, or null when nothing is known about what it calls.</summary>
    public static CallSignature? Called(AnalysisResult result, Expr call)
    {
        var signatures = Of(result, call);
        if (signatures.Count <= 1) return signatures.FirstOrDefault();

        var arguments = ArgumentsOf(call);
        return signatures.FirstOrDefault(signature => signature.RequiredArguments <= arguments.Count
                && arguments.Select((argument, index) => Accepts(result, signature, argument, index)).All(accepts => accepts))
            ?? signatures[Fitting(result, signatures, arguments, Math.Max(arguments.Count - 1, 0))];
    }

    private static bool Accepts(AnalysisResult result, CallSignature signature, Expr argument, int index)
    {
        if (signature.ArgumentType(index) is not { } expected) return false;
        return result.Snapshot.Names.TypeOf(result, argument) is not { } type || type.Kind == TypeKind.PrimitiveAny || ExpectedTypeAtCursor.Fits(type, expected);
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

        var written = member != null ? new WrittenName(member.FieldName, WrittenRole.MemberAccess, member) : default;
        var methods = member != null && names.ReceiverOf(result, written) is { } receiver
            ? Methods(result, receiver, member.FieldName.Name, names.IsTypeName(result, member.Object)).Select(signature => signature with { TakesReceiver = false }).ToList()
            : [];
        if (methods.Count > 0) return methods;

        return names.TypeOf(result, callee) is FunctionType function ? [new CallSignature(function, member?.FieldName.Name ?? "function", null, false)] : [];
    }

    /// <summary>The functions declared under the name of the symbol <paramref name="id"/> in its scope, or the function a variable holds.</summary>
    private static IEnumerable<CallSignature> Functions(AnalysisResult result, SymID id)
    {
        var snapshot = result.Snapshot;
        if (!snapshot.TryGetSymbol(id, out var symbol)) return [];

        var overloads = symbol.Kind == NebraSymbolKind.Function
            ? snapshot.Names.FunctionsBeside(symbol)
            : [symbol];
        return overloads
            .Where(overload => snapshot.Names.TypeOf(overload.ID) is FunctionType)
            .Select(overload => new CallSignature((FunctionType)snapshot.Names.TypeOf(overload.ID)!, overload.Name,
                snapshot.TryGetDeclaration(overload.DeclaringNode, out var node) && node is Decl declaration ? declaration.Doc : null, false));
    }

    private static IEnumerable<CallSignature> Constructors(AnalysisResult result, ClassType? classType, string name)
    {
        for (var current = classType; current != null; current = current.BaseClass)
        {
            if (current.ConstructorOverloads.Count == 0) continue;

            var declared = (result.Snapshot.Names.DeclarationOf(current) as ClassDecl)?.Constructors;
            return current.ConstructorOverloads.Select((constructor, index) =>
                new CallSignature(constructor, name, declared != null && index < declared.Count ? declared[index].Doc : null, false));
        }

        return [];
    }

    private static IEnumerable<CallSignature> Methods(AnalysisResult result, NebraType receiver, string name, bool isStatic)
    {
        var types = result.Types;
        return receiver switch
        {
            UnionType union => union.Types.Where(member => member.Kind != TypeKind.PrimitiveNil).SelectMany(member => Methods(result, member, name, isStatic)),
            LiteralType literal => Methods(result, literal.BaseType, name, isStatic),
            TypeParameterType parameter when types.GetByID(parameter.ExtendsBound ?? parameter.ImplementsBounds.FirstOrDefault(TypID.Invalid), out var bound) => Methods(result, bound, name, isStatic),
            ClassType classType when isStatic => ClassesOf(classType).SelectMany(current => Declared(result, current, name, current.StaticMethodOverloads.GetValueOrDefault(name) ?? [])),
            ClassType classType => FirstOf(
                OverloadSignature.InstanceOverloads(classType, name).SelectMany(overload => Declared(result, overload.Owner, name, [overload.Function])),
                InterfaceMethods(result, NebraType.ImplementedInterfaces(classType), name),
                Extensions(result, classType, name)),
            InterfaceType interfaceType => FirstOf(
                InterfaceMethods(result, NebraType.BaseInterfacesOf(interfaceType).Prepend(interfaceType), name),
                Extensions(result, interfaceType, name)),
            StructType structType => structType.Fields.Where(field => field.Name.Name == name).Select(field => field.Type).OfType<FunctionType>().Select(function => new CallSignature(function, name, null, false)),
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
        return interfaces.SelectMany(current => Declared(result, current, name, current.MethodOverloads.GetValueOrDefault(name)
            ?? (current.Methods.TryGetValue(name, out var method) ? [method] : [])));
    }

    private static IEnumerable<CallSignature> Extensions(AnalysisResult result, NebraType receiver, string name)
    {
        var (method, target) = NebraType.ResolveExtension(receiver, name, result.Types.PrimFunction);
        return method == null ? [] : [new CallSignature(method, name, target?.ExtensionMethodNodes.GetValueOrDefault(name)?.Doc, false)];
    }

    /// <summary>The <paramref name="overloads"/> <paramref name="owner"/> declares as <paramref name="name"/>, each with the documentation of the declaration that has its parameters.</summary>
    private static IEnumerable<CallSignature> Declared(AnalysisResult result, NebraType owner, string name, IReadOnlyList<FunctionType> overloads)
    {
        IEnumerable<(string Name, List<Parameter> Parameters, DocComment? Doc)> declared = result.Snapshot.Names.DeclarationOf(owner) switch
        {
            ClassDecl declaration => declaration.Methods.Select(method => (method.Name.Name, method.Parameters, method.Doc)),
            InterfaceDecl declaration => declaration.Methods.Select(method => (method.Name.Name, method.Parameters, method.Doc)),
            _ => [],
        };
        var methods = declared.Where(method => method.Name == name).ToList();

        return overloads.Select(overload =>
        {
            var parameters = overload.ParamNames.SkipWhile(parameter => parameter == "self").ToList();
            var method = methods.Find(candidate => candidate.Parameters.Where(parameter => !parameter.IsVararg).Select(parameter => parameter.Name.Name).SkipWhile(parameter => parameter == "self").SequenceEqual(parameters));
            return new CallSignature(overload, name, method.Doc, false);
        });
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
