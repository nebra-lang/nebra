using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>A function a type of a union has under a name: a method of it, or one a field or getter holds.</summary>
    private readonly record struct UnionMethod(Type Receiver, FunctionType Function, bool IsHeld);

    /// <summary>
    /// The method <paramref name="name"/> of every type in <paramref name="union"/>, or the function it
    /// holds under that name; <c>null</c> when one of them has none. Methods of extensions are left out,
    /// since which function runs is decided while compiling.
    /// </summary>
    private List<UnionMethod>? MethodsOfEveryMember(PassContext pc, UnionType union, string name)
    {
        var methods = new List<UnionMethod>();
        foreach (var member in union.Types.Select(member => GetType(pc, MemberTypeOf(pc, member.ID, name))))
        {
            var method = ResolveMethodOnType(pc, member, name);
            var held = method == null || member is StructType;
            if (method == null && ResolveExtensionMethod(pc, member, name).Item1 == null)
            {
                method = LibraryMethodOf(member, name);
                held = method == null;
                method ??= MemberOf(pc, member, name) as FunctionType;
            }

            if (method == null) return null;
            methods.Add(new UnionMethod(member, method, held));
        }

        return methods;
    }

    /// <summary>Checks a call to a method <paramref name="name"/> each type of a union has, and gives the type of what any of them returns.</summary>
    private TypID CallMemberMethods(PassContext pc, NameRef name, List<UnionMethod> methods, CallArguments arguments, bool isAwaited, out CheckedCall? called)
    {
        called = null;
        var results = new List<TypID>();
        var calls = new List<CheckedCall?>();
        var reported = pc.Diag.Count;
        foreach (var (receiver, method, isHeld) in methods)
        {
            results.Add(isHeld ? CallHeldFunction(pc, name, method, receiver.ID, arguments, isAwaited, out var call) : CallMethod(receiver, method, out call));
            if (pc.Diag.Count > reported) return pc.Types.PrimAny.ID;
            calls.Add(call);
        }

        called = OneOf(calls);
        return JoinResults(pc, results);

        TypID CallMethod(Type receiver, FunctionType method, out CheckedCall? call)
        {
            call = null;
            var passesReceiver = Type.ClassOf(receiver) != null || StartsWithSelfParam(method) || Type.LibraryMethodsOf(receiver).Any();
            var passed = passesReceiver ? arguments.WithReceiver(Type.ClassOf(receiver)?.ID ?? receiver.ID) : arguments;
            var (overloads, sides) = CollectMethodOverloads(pc, receiver, name.Name, staticOnly: false);
            if (overloads.Count < 2) return CompleteCall(pc, method, passed, isAwaited, out call);
            if (PickMethod(pc, receiver, name, overloads, sides, passed, isAwaited) is { } picked)
                return CompleteCall(pc, ThroughMember(pc, receiver, name.Name, picked, overloads, passed), passed, isAwaited, out call);

            ReportNoMatchingOverload(pc, name.Name, overloads, passed, passesReceiver);
            return pc.Types.PrimAny.ID;
        }
    }

    /// <summary>What a call of <paramref name="picked"/> gives on a value that is a <paramref name="receiver"/> only at times, so the function under the plain name is called.</summary>
    private PickedOverload ThroughMember(PassContext pc, Type receiver, string name, PickedOverload picked, IReadOnlyList<FunctionType> overloads, CallArguments arguments) => Type.ClassOf(receiver) is { } classType
        ? ThroughPlainName(pc, classType, name, picked, arguments, receiver is ClassTableType)
        : ThroughValue(pc, receiver, picked, overloads, arguments);

    /// <summary>The call that is any of <paramref name="calls"/>, <c>null</c> when one of them runs an unknown function.</summary>
    private static CheckedCall? OneOf(List<CheckedCall?> calls) =>
        calls.Count > 0 && calls.TrueForAll(call => call != null) ? calls[0]! with { Others = calls.Skip(1).Select(call => call!).ToList() } : null;

    /// <summary>
    /// The type of the values a call gives that returns any of <paramref name="results"/>: where one of them has
    /// several, those at the same place joined, and <c>nil</c> in the place of those another one does not have.
    /// </summary>
    private static TypID JoinResults(PassContext pc, List<TypID> results)
    {
        var types = results.Select(result => pc.Pkg!.Types.GetByID(result, out var type) ? type : pc.Types.PrimAny).ToList();
        if (types.Exists(type => type.Kind == TypeKind.PrimitiveAny) || !types.Exists(type => type is TupleType or VariadicType)) return JoinTypes(pc, types);

        var count = types.Max(type => type is TupleType tuple ? tuple.Fields.Count(field => field.Type is not VariadicType) : type is VariadicType ? 0 : 1);
        var values = Enumerable.Range(0, count).Select(place => JoinTypes(pc, results.Select(result => ValueAt(result, place)))).ToList();
        var tails = types.Select(type => type as VariadicType ?? (type as TupleType)?.Fields.LastOrDefault()?.Type as VariadicType).OfType<VariadicType>().Select(tail => tail.ElementType).ToList();
        if (tails.Count > 0) values.Add(pc.Types.VariadicOf(pc.Types.GetByID(JoinTypes(pc, tails), out var further) ? further : pc.Types.PrimAny).ID);

        return pc.Types.TupleOf(values.Select(value => new TupleType.Field(pc.Types.GetByID(value, out var type) ? type : pc.Types.PrimAny)));

        Type ValueAt(TypID result, int place) => pc.Types.GetByID(ReturnedAt(pc, result, place), out var type) ? type : pc.Types.PrimNil;
    }

    /// <summary>
    /// Types calling a value of a union, each type of which can be called: with what any of them returns, and
    /// with the first one that does not take <paramref name="arguments"/> reported. An operator of an extension
    /// is left out, since which function runs is decided while compiling.
    /// </summary>
    private bool TryCallEveryMember(PassContext pc, Type type, CallArguments arguments, bool isAwaited, out TypID result, out CheckedCall? called)
    {
        result = pc.Types.PrimAny.ID;
        called = null;
        if (type is not UnionType union) return false;

        var results = new List<TypID>();
        var calls = new List<CheckedCall?>();
        var reported = pc.Diag.Count;
        foreach (var member in union.Types.Select(member => GetType(pc, MemberTypeOf(pc, member.ID))))
        {
            CheckedCall? call = null;
            if (member.Kind is TypeKind.PrimitiveAny or TypeKind.PrimitiveFunction) results.Add(pc.Types.PrimAny.ID);
            else if (member is FunctionType { Overloads.Count: 0 } function) results.Add(CompleteCall(pc, function, arguments, isAwaited, out call));
            else if (TryCallHeld(pc, member, arguments, out var held)) results.Add(held);
            else return false;

            if (pc.Diag.Count > reported) return true;
            calls.Add(call);
        }

        result = JoinResults(pc, results);
        called = OneOf(calls);
        return true;
    }

    /// <summary>
    /// The type of the member <paramref name="name"/> read from a value of <paramref name="union"/>:
    /// of each type that has it, and <c>nil</c> for those that do not. <c>null</c> when none has.
    /// </summary>
    private TypID? MemberOfUnion(PassContext pc, UnionType union, string name)
    {
        var members = union.Types.Select(member => GetType(pc, MemberTypeOf(pc, member.ID, name))).ToList();
        if (members.Any(member => member.Kind is TypeKind.PrimitiveAny or TypeKind.TypeParameter or TypeKind.PrimitiveUserdata)) return pc.Types.PrimAny.ID;

        var found = members.Select(member => MemberOf(pc, member, name)).ToList();
        return found.All(type => type == null) ? null : JoinTypes(pc, found.Select(type => type ?? pc.Types.PrimNil));
    }

    /// <summary>The type of the field, property or method <paramref name="name"/> of a value of <paramref name="type"/>, if it has one.</summary>
    private Type? MemberOf(PassContext pc, Type type, string name) => type switch
    {
        TableMapType map when map.KeyType.Kind is TypeKind.PrimitiveString or TypeKind.PrimitiveAny => map.ValueType,
        UnionType union => pc.Pkg!.Types.GetByID(MemberOfUnion(pc, union, name) ?? TypID.Invalid, out var joined) ? joined : null,
        ClassType => PropertyOf(type, name) ?? MethodOf(type, name),
        ClassTableType { Class: var classType } => StaticMemberOf(pc, classType, name) ?? MethodOf(classType, name),
        _ => Type.FieldTypeOf(type, name) ?? MethodOf(type, name) ?? LibraryMethodOf(type, name) ?? OpenLibraryMember(pc, type),
    };

    /// <summary>The type of the field <paramref name="name"/> of a value of <paramref name="type"/>, or what a getter of its class gives.</summary>
    private static Type? PropertyOf(Type type, string name) => Type.FieldTypeOf(type, name)
        ?? (type is ClassType classType ? Type.ClassChainOf(classType).Select(current => current.Getters.GetValueOrDefault(name)?.ReturnType).FirstOrDefault(result => result != null) : null);

    /// <summary>
    /// The type of <c>value[key]</c> where <paramref name="union"/> holds only tables: what the lists
    /// and maps among them hold, and <c>any</c> as soon as one of them has fields.
    /// </summary>
    private static TypID EntryOfUnion(PassContext pc, UnionType union) => JoinTypes(pc, union.Types.Select(member => member switch
    {
        TableArrayType list => list.ElementType,
        TableMapType map => map.ValueType,
        _ => pc.Types.PrimAny,
    }));

    /// <summary>
    /// Whether <c>value[key]</c> may be any field of a type with fields: the name in <paramref name="key"/>
    /// is only known when the program runs. Not where every type has to be spelled out.
    /// </summary>
    private bool TakesUnknownKey(PassContext pc, TypID key) =>
        pc.Config.Rules.AllowAny && IsTypeAssignable(pc, pc.Types.PrimString.ID, key);

    /// <summary>Reports reading a field no value of <paramref name="type"/> has, whose type is <c>any</c> then.</summary>
    private TypID ReportNoSuchField(PassContext pc, Diagnostics.TextSpan span, string name, Type type)
    {
        var help = (type, name) switch
        {
            (EnumType value, _) when value.Members.Exists(member => member.Name == name) => $"this is a value of the enum; its members belong to the enum itself: '{value.Name}.{name}'",
            ({ Kind: TypeKind.PrimitiveString }, "length" or "size" or "count") => "write '#' in front of the string for its length",
            (TableArrayType, "length" or "size" or "count" or "n") => "write '#' in front of the list for its length",
            (TableArrayType, "push" or "add" or "append" or "insert") => "add an element with 'table.insert(list, value)'",
            (TableArrayType, _) => "a list has elements under numbers only; for one with fields leave out the type of the variable that creates it",
            _ => "check the name for a typo",
        };
        pc.Diag.ReportWithHelp(span, DiagnosticCode.ErrNoSuchField, help, null, TypeName(pc, type.ID), name);
        return pc.Types.PrimAny.ID;
    }

    /// <summary>
    /// The type <paramref name="dot"/> reads its member from. A module that is only declared may be
    /// more than its members when a default import names it, yet those it has are known.
    /// </summary>
    private TypID ReceiverOf(PassContext pc, DotAccessExpr dot)
    {
        var receiver = SynthesizeOne(pc, dot.Object);
        return ClassReference.ModuleOf(pc.Pkg!, dot.Object) is { IsComplete: false } module && module.Members.ContainsKey(dot.FieldName.Name) ? module.Table : receiver;
    }

    /// <summary>Reports reading a name off a whole module that it does not export, as importing that name would.</summary>
    private bool ReportsMissingExport(PassContext pc, DotAccessExpr dot)
    {
        if (ClassReference.ModuleOf(pc.Pkg!, dot.Object) is not { } module) return false;
        if (module.Exports.Symbols.TryGetValue(dot.FieldName.Name, out var exported) && module.Exports.Package.Syms.GetByID(exported, out var symbol)
            && ReportsTypeAsValue(pc, dot.FieldName, symbol)) return true;

        var code = module.Exports.Declares(dot.FieldName.Name) ? DiagnosticCode.ErrSymbolNotExported : DiagnosticCode.ErrSymbolNotFound;
        pc.Diag.Report(dot.FieldName.Span, code, dot.FieldName.Name, module.Name);
        return true;
    }

    private static TypID JoinTypes(PassContext pc, IEnumerable<Type> types)
    {
        var distinct = types.DistinctBy(type => type.ID).ToList();
        if (distinct.Any(type => type.Kind == TypeKind.PrimitiveAny)) return pc.Types.PrimAny.ID;
        return distinct.Count == 1 ? distinct[0].ID : pc.Types.UnionOf(distinct);
    }
}
