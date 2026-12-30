using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Codegen;

/// <summary>
/// The names the type arguments of a generic object are recorded and checked under at runtime: the
/// same for the same type.
/// </summary>
public static class RuntimeTypeNames
{
    /// <summary>The name of <paramref name="type"/>, or <c>null</c> for one that contains a type parameter or a wildcard.</summary>
    public static string? Of(Type type)
    {
        switch (type)
        {
            case TypeParameterType or SupertypeOf:
                return null;
            case ClassType classType:
                return WithArguments(classType.Name, classType.GenericDefinition != null ? classType.TypeArguments.Select(Of) : []);
            case InterfaceType interfaceType:
                return WithArguments(interfaceType.Name, interfaceType.GenericDefinition != null ? interfaceType.TypeArguments.Select(Of) : []);
            case EnumType enumType:
                return enumType.Name;
            case LiteralType literal:
                return literal.Value.Text;
            case TableArrayType array:
                return Of(array.ElementType) is { } element ? element + "[]" : null;
            case TableMapType { IsTable: false } map:
                return Of(map.KeyType) is { } key && Of(map.ValueType) is { } value ? "{" + key + ":" + value + "}" : null;
            case UnionType union:
            {
                var members = union.Types.Select(Of).ToList();
                return members.Any(member => member == null) ? null : string.Join("|", members.OrderBy(member => member, StringComparer.Ordinal));
            }
            case TableMapType or StructType or TupleType or ClassTableType:
                return "table";
        }

        return type.Kind switch
        {
            TypeKind.PrimitiveNil => "nil",
            TypeKind.PrimitiveNumber => "number",
            TypeKind.PrimitiveString => "string",
            TypeKind.PrimitiveBool => "boolean",
            TypeKind.PrimitiveThread => "thread",
            TypeKind.PrimitiveUserdata => "userdata",
            TypeKind.Function or TypeKind.PrimitiveFunction => "function",
            _ => "any",
        };
    }

    /// <summary>
    /// The name of <paramref name="type"/>, followed by those of the <paramref name="tested"/> types its values fit as
    /// well, such as <c>Animal</c> for a <c>Dog</c>.
    /// </summary>
    public static IEnumerable<string> Fitting(Type type, IEnumerable<Type> tested, TypeTable types)
    {
        var others = tested.Where(target => TypeExtensions.Takes(target, type, types)).Select(Of).OfType<string>().Order(StringComparer.Ordinal);
        return new[] { Of(type) }.OfType<string>().Concat(others).Distinct();
    }

    /// <summary>The names of the types that fit where <paramref name="type"/> is wanted, one for each member of a union.</summary>
    public static IEnumerable<string> Accepted(Type type) =>
        (type is UnionType union ? union.Types : [type]).Select(Of).OfType<string>().Distinct();

    /// <summary>Whether every one of <paramref name="types"/> has a name, so values can be checked for it.</summary>
    public static bool AreKnown(IEnumerable<Type> types) => types.All(type => Of(type) != null);

    private static string? WithArguments(string name, IEnumerable<string?> arguments)
    {
        var names = arguments.ToList();
        if (names.Count == 0) return name;
        return names.Any(argument => argument == null) ? null : $"{name}<{string.Join(",", names)}>";
    }
}
