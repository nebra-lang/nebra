using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// The method <paramref name="name"/> of every type in <paramref name="union"/>, with the type it
    /// belongs to; <c>null</c> when one of them has none. Methods of extensions are left out, since
    /// which function runs is decided while compiling.
    /// </summary>
    private List<(Type Receiver, FunctionType Method)>? MethodsOfEveryMember(PassContext pc, UnionType union, string name)
    {
        var methods = new List<(Type, FunctionType)>();
        foreach (var member in union.Types.Select(member => GetType(pc, MemberTypeOf(pc, member.ID, name))))
        {
            var method = ResolveMethodOnType(pc, member, name);
            if (method == null && ResolveExtensionMethod(pc, member, name).Item1 == null) method = LibraryMethodOf(member, name);
            if (method == null) return null;
            methods.Add((member, method));
        }

        return methods;
    }

    /// <summary>Checks a call to a method each type of a union has, and gives the type of what any of them returns.</summary>
    private TypID CallMemberMethods(PassContext pc, List<(Type Receiver, FunctionType Method)> methods, CallArguments arguments)
    {
        var results = new List<Type>();
        foreach (var (receiver, method) in methods)
        {
            var passesReceiver = receiver is ClassType || StartsWithSelfParam(method) || Type.LibraryMethodsOf(receiver).Any();
            var passed = passesReceiver ? arguments.WithReceiver(receiver.ID) : arguments;
            var fits = Takes(pc, method, passed);
            results.Add(GetType(pc, CompleteCall(pc, method, passed)));
            if (!fits) break;
        }

        return JoinTypes(pc, results);
    }

    /// <summary>
    /// Types calling a value of a union, each type of which can be called: with what any of them returns, and
    /// with the first one that does not take <paramref name="arguments"/> reported. An operator of an extension
    /// is left out, since which function runs is decided while compiling.
    /// </summary>
    private bool TryCallEveryMember(PassContext pc, Type type, CallArguments arguments, out TypID result)
    {
        result = pc.Types.PrimAny.ID;
        if (type is not UnionType union) return false;

        var results = new List<Type>();
        var reported = pc.Diag.Diagnostics.Count;
        foreach (var member in union.Types.Select(member => GetType(pc, MemberTypeOf(pc, member.ID))))
        {
            if (member.Kind is TypeKind.PrimitiveAny or TypeKind.PrimitiveFunction) results.Add(pc.Types.PrimAny);
            else if (member is FunctionType { Overloads.Count: 0 } function) results.Add(GetType(pc, CompleteCall(pc, function, arguments)));
            else if (TryCallHeld(pc, member, arguments, out var held)) results.Add(GetType(pc, held));
            else return false;

            if (pc.Diag.Diagnostics.Count > reported) return true;
        }

        result = JoinTypes(pc, results);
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
        ClassType classType => Type.FieldTypeOf(type, name)
            ?? Type.ClassChainOf(classType).Select(current => current.Getters.GetValueOrDefault(name)?.ReturnType).FirstOrDefault(result => result != null)
            ?? MethodOf(type, name),
        _ => Type.FieldTypeOf(type, name) ?? MethodOf(type, name) ?? LibraryMethodOf(type, name),
    };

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
