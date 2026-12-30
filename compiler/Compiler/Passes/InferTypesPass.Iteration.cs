using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// Reports a loop over a value that is no iterator, which Lua only finds out when it runs:
    /// <c>for value in list</c> needs <c>ipairs(list)</c>.
    /// </summary>
    private void CheckIterated(PassContext pc, GenericForStmt loop, TypID iterated)
    {
        var type = GetType(pc, ApparentType(pc, FirstValue(pc, iterated)));
        if (type.Kind != TypeKind.PrimitiveNil) EnsureNotNil(pc, loop.Iterators[0].Span, type.ID);

        var members = IteratedTypes(pc, iterated);
        if (members.Any(member => CanIterate(pc, member))) return;

        var help = members.All(member => member is TableArrayType)
            ? "loop over 'ipairs(...)' of the list, as in 'for index, value in ipairs(list) do'"
            : members.All(member => LuaTypeNames(member) is ["number"] && member is not EnumType)
                ? "loop over a range, as in 'for i in 1..count do'"
                : members.All(member => LuaTypeNames(member) is ["table"])
                    ? "loop over 'pairs(...)' of the table, as in 'for key, value in pairs(table) do'"
                    : null;
        pc.Diag.ReportWithHelp(loop.Iterators[0].Span, DiagnosticCode.ErrNotIterable, help, null, TypeName(pc, type.ID));
    }

    /// <summary>
    /// The <c>iterator()</c> methods a loop over a single value calls: one for each type the value may have, which takes no
    /// arguments. <c>null</c> when one of the types has none.
    /// </summary>
    private List<FunctionType>? IteratorMethodsOf(PassContext pc, GenericForStmt loop, List<TypID> iterated)
    {
        if (loop.Iterators.Count != 1) return null;

        var methods = IteratedTypes(pc, iterated[0]).Select(type => IteratorMethodOf(pc, type)).ToList();
        if (methods.Count == 0 || methods.Contains(null)) return null;

        EnsureNotNil(pc, loop.Iterators[0].Span, FirstValue(pc, iterated[0]));
        return methods.OfType<FunctionType>().ToList();
    }

    private FunctionType? IteratorMethodOf(PassContext pc, Type type)
    {
        if (type is not (ClassType or ClassTableType or InterfaceType or StructType or TypeParameterType) && type.Kind != TypeKind.Parameterized) return null;

        var method = ResolveMethodOnType(pc, type, "iterator");
        var receiverCount = method is { ParamNames: ["self", ..] } ? 1 : 0;
        return method != null && method.MinParamCount <= receiverCount ? method : null;
    }

    /// <summary>
    /// Whether a value of the type <paramref name="iterated"/> may have an <c>iterator()</c> method, which is looked up while
    /// the loop starts: the type is not known, or only some of the types of a union have one.
    /// </summary>
    private bool MayHaveIteratorMethod(PassContext pc, TypID iterated) =>
        IteratedTypes(pc, iterated).Any(type => type is TypeParameterType or TableMapType { IsTable: true } || type.Kind == TypeKind.PrimitiveAny || IteratorMethodOf(pc, type) != null);

    /// <summary>The types a value that is looped over may have, apart from <c>nil</c>.</summary>
    private List<Type> IteratedTypes(PassContext pc, TypID iterated)
    {
        var type = GetType(pc, ApparentType(pc, FirstValue(pc, iterated)));
        return type is UnionType union ? union.Types.Where(member => member.Kind != TypeKind.PrimitiveNil).ToList() : [type];
    }

    /// <summary>
    /// Types the variables of a loop over <c>iterator()</c>: what the iterator function returns, when the method declares
    /// one, and <c>any</c> otherwise.
    /// </summary>
    private void InferIteratedVarTypes(PassContext pc, GenericForStmt loop, List<FunctionType> iteratorMethods)
    {
        for (var i = 0; i < loop.VarNames.Count; i++)
        {
            var types = iteratorMethods.Select(method => IteratedAt(pc, method, i)).Distinct().Select(value => GetType(pc, value)).ToList();
            var type = types is [var only] ? only.ID : types.Exists(value => value.Kind == TypeKind.PrimitiveAny) ? pc.Types.PrimAny.ID : pc.Types.UnionOf(types);
            pc.Pkg!.Syms.SetType(loop.VarNames[i].Sym, i == 0 ? StripNil(pc, type) : type);
        }
    }

    private TypID IteratedAt(PassContext pc, FunctionType iteratorMethod, int index)
    {
        var returned = iteratorMethod.ReturnType is TupleType { Fields: [var first, ..] } ? first.Type : iteratorMethod.ReturnType;
        if (returned is not FunctionType step) return pc.Types.PrimAny.ID;

        var values = step.ReturnType is TupleType results ? results.Fields.Select(field => field.Type.ID).ToList() : [step.ReturnType.ID];
        return index < values.Count ? CollapseVariadic(pc, values[index]) : pc.Types.PrimAny.ID;
    }

    private bool CanIterate(PassContext pc, Type type) =>
        type is FunctionType or TableMapType { IsTable: true } or TypeParameterType
        || type.Kind is TypeKind.PrimitiveAny or TypeKind.PrimitiveFunction or TypeKind.PrimitiveNever or TypeKind.PrimitiveUserdata
        || ResolveMethodOnType(pc, type, "iterator") != null
        || type is ClassType && CollectMethodOverloads(pc, type, CallOperator, staticOnly: false) is { Item1.Count: > 0 }
        || type is StructType structure && structure.Fields.Any(field => field.IsMeta);
}
