using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// Assignability to and from the types that only say what a value is to Lua. <c>function</c> and
    /// <c>table</c> take every such value, and are themselves as unchecked as <c>any</c> where a
    /// signature, a list or a table with fields is wanted. A class stays closed to a <c>table</c>,
    /// since only <c>new</c> makes its instances. A type parameter without a bound may stand for one.
    /// <c>userdata</c> takes what the host declares.
    /// </summary>
    private bool FitsCategory(PassContext pc, TypID destination, TypID source)
    {
        if (!pc.Pkg!.Types.GetByID(destination, out var wanted) || !pc.Pkg.Types.GetByID(source, out var given)) return false;
        if (wanted.Kind == TypeKind.PrimitiveFunction) return given is FunctionType;
        if (given.Kind == TypeKind.PrimitiveFunction) return wanted is FunctionType;
        if (wanted.Kind == TypeKind.PrimitiveUserdata) return given is ClassType or ClassTableType or InterfaceType && LuaTypeNames(given).Contains("userdata");
        if (IsAnyTable(wanted)) return given is ClassType or ClassTableType or InterfaceType or StructType or UtilityType or TableArrayType or TableMapType or TypeParameterType { ExtendsBound: null, ImplementsBounds.Count: 0 };
        return IsAnyTable(given) && wanted is TableArrayType or TableMapType or StructType or InterfaceType;
    }

    /// <summary>Whether <paramref name="type"/> is <c>table</c>, a table of which nothing else is known.</summary>
    private static bool IsAnyTable(Type type) => type is TableMapType { IsTable: true };

    /// <summary>
    /// Whether an object of the class or interface <paramref name="source"/> has every field of
    /// <paramref name="shape"/>, as <c>Pick&lt;User, "name"&gt;</c> asks of a <c>User</c>. Members
    /// other code cannot reach do not count, and of a class itself only the static ones do.
    /// </summary>
    private bool HasEveryField(PassContext pc, Type source, StructType shape)
    {
        return shape.Fields.Where(field => !field.IsMeta).All(field =>
        {
            var name = field.Name.Name;
            var isHidden = Type.ClassOf(source) is { } classType && classType.MembersNamed(name).FirstOrDefault() is { Visibility: not MemberVisibility.Public };
            var held = isHidden ? null : source is ClassTableType table ? StaticMemberOf(pc, table.Class, name) : MemberOf(pc, source, name);
            return held is { } member ? IsTypeAssignable(pc, field.Type.ID, member.ID) : TakesNil(pc, field.Type.ID);
        });
    }

    /// <summary>
    /// What keeps a table of type <paramref name="actual"/> from being a <paramref name="expected"/>:
    /// the members it lacks, those a contract does not know, otherwise the first field of another
    /// type. <c>null</c> for other types.
    /// </summary>
    private string? UnfitMember(PassContext pc, TypID expected, TypID actual)
    {
        if (!pc.Types.GetByID(actual, out var given) || given is not StructType table) return null;
        if (!pc.Types.GetByID(StripNil(pc, expected), out var wanted)) return null;

        var contracts = wanted is InterfaceType contract ? Type.BaseInterfacesOf(contract).Prepend(contract).ToList() : [];
        var fields = wanted is StructType shape
            ? shape.Fields.Where(field => !field.IsMeta).Select(field => (field.Name.Name, field.Type)).ToList()
            : contracts.SelectMany(part => part.Fields.Select(field => (field.Key, field.Value.Type))).ToList();
        var missing = fields.Where(field => Type.FieldTypeOf(table, field.Item1) == null && !IsNullable(pc, field.Item2.ID)).Select(field => field.Item1)
            .Concat(contracts.SelectMany(part => part.Methods.Keys).Where(method => Type.FieldTypeOf(table, method) == null))
            .Distinct().Select(name => $"'{name}'").ToList();
        var unknown = wanted is InterfaceType { IsContract: true } strict ? FieldsOutside(table, strict).Select(field => $"'{field}'").ToList() : [];
        var problems = new List<string>();
        if (missing.Count > 0) problems.Add($"it has no {string.Join(", ", missing)}");
        if (unknown.Count > 0) problems.Add($"'{TypeName(pc, wanted.ID)}' has no {string.Join(", ", unknown)}");
        if (problems.Count > 0) return string.Join(", and ", problems);

        var (name, type) = fields.FirstOrDefault(field => Type.FieldTypeOf(table, field.Item1) is { } held && !IsTypeAssignable(pc, field.Item2.ID, held.ID));
        return name == null ? null : $"its '{name}' is a '{TypeName(pc, Type.FieldTypeOf(table, name)!.ID)}', not a '{TypeName(pc, type.ID)}'";
    }
}
