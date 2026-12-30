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

        var members = type is UnionType union ? union.Types.Where(member => member.Kind != TypeKind.PrimitiveNil).ToList() : [type];
        if (members.Any(member => CanIterate(pc, member))) return;

        var help = members.All(member => member is TableArrayType)
            ? "loop over 'ipairs(...)' of the list, as in 'for index, value in ipairs(list) do'"
            : members.All(member => LuaTypeNames(member) is ["number"] && member is not EnumType)
                ? "loop over a range, as in 'for i in 1..count do'"
                : members.All(member => member is EnumType || LuaTypeNames(member) is ["table"])
                    ? "loop over 'pairs(...)' of the table, as in 'for key, value in pairs(table) do'"
                    : null;
        pc.Diag.ReportWithHelp(loop.Iterators[0].Span, DiagnosticCode.ErrNotIterable, help, null, TypeName(pc, type.ID));
    }

    private bool CanIterate(PassContext pc, Type type) =>
        type is FunctionType or TableMapType { IsTable: true } or TypeParameterType
        || type.Kind is TypeKind.PrimitiveAny or TypeKind.PrimitiveFunction or TypeKind.PrimitiveNever or TypeKind.PrimitiveUserdata
        || ResolveMethodOnType(pc, type, "iterator") != null
        || type is ClassType && CollectMethodOverloads(pc, type, CallOperator, staticOnly: false) is { Item1.Count: > 0 }
        || type is StructType structure && structure.Fields.Any(field => field.IsMeta);
}
