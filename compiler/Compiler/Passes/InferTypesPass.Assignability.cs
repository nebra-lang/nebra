using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// Assignability to and from the types that only say what a value is to Lua. <c>function</c> and
    /// <c>table</c> take every such value, and are themselves as unchecked as <c>any</c> where a
    /// signature, a list or a table with fields is wanted. A class stays closed to a <c>table</c>,
    /// since only <c>new</c> makes its instances. The name of an enum is its table, and a type parameter
    /// without a bound may stand for one. <c>userdata</c> takes what the host declares.
    /// </summary>
    private bool FitsCategory(PassContext pc, TypID destination, TypID source)
    {
        if (!pc.Pkg!.Types.GetByID(destination, out var wanted) || !pc.Pkg.Types.GetByID(source, out var given)) return false;
        if (wanted.Kind == TypeKind.PrimitiveFunction) return given is FunctionType;
        if (given.Kind == TypeKind.PrimitiveFunction) return wanted is FunctionType;
        if (wanted.Kind == TypeKind.PrimitiveUserdata) return given is ClassType or InterfaceType && LuaTypeNames(given).Contains("userdata");
        if (IsAnyTable(wanted)) return given is ClassType or InterfaceType or StructType or TableArrayType or TableMapType or EnumType or TypeParameterType { ExtendsBound: null, ImplementsBounds.Count: 0 };
        return IsAnyTable(given) && wanted is TableArrayType or TableMapType or StructType or InterfaceType;
    }

    /// <summary>Whether <paramref name="type"/> is <c>table</c>, a table of which nothing else is known.</summary>
    private static bool IsAnyTable(Type type) => type is TableMapType { IsTable: true };

    /// <summary>
    /// Whether an object of the class or interface <paramref name="source"/> has every field of
    /// <paramref name="shape"/>, as <c>Pick&lt;User, "name"&gt;</c> asks of a <c>User</c>. Members
    /// other code cannot reach do not count.
    /// </summary>
    private bool HasEveryField(PassContext pc, Type source, StructType shape)
    {
        return shape.Fields.Where(field => !field.IsMeta).All(field =>
        {
            var name = field.Name.Name;
            var isHidden = source is ClassType classType && (FindPrivateOwner(classType, name) ?? FindProtectedOwner(classType, name)) != null;
            return !isHidden && MemberOf(pc, source, name) is { } member ? IsTypeAssignable(pc, field.Type.ID, member.ID) : TakesNil(pc, field.Type.ID);
        });
    }
}
