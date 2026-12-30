using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Codegen;

/// <summary>
/// The names the type arguments of a generic object are recorded and checked under at runtime: the
/// same for the same type.
/// </summary>
public static class RuntimeTypeNames
{
    /// <summary>How many names a type with type arguments is listed under at most, as every one of them may fit several types.</summary>
    private const int MaxNames = 32;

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
            case TableMapType or StructType or TupleType:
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

    /// <summary>The names of the types a value of <paramref name="type"/> fits, its own and those of what it extends and implements.</summary>
    public static IEnumerable<string> Fitting(Type type)
    {
        var names = type switch
        {
            ClassType classType => Type.ClassChainOf(classType).SelectMany(current => Instantiations(current.Name, current.GenericDefinition, current.TypeArguments))
                .Concat(Type.ImplementedInterfaces(classType).SelectMany(current => Instantiations(current.Name, current.GenericDefinition, current.TypeArguments)))
                .Append("table"),
            InterfaceType interfaceType => Type.BaseInterfacesOf(interfaceType).Prepend(interfaceType)
                .SelectMany(current => Instantiations(current.Name, current.GenericDefinition, current.TypeArguments))
                .Append("table"),
            LiteralType literal => [Of(literal)!, Of(literal.BaseType)!],
            EnumType { BaseType: not UnionType } enumeration => [enumeration.Name, Of(enumeration.BaseType)!],
            TableArrayType list => Fitting(list.ElementType).Select(element => element + "[]").Append("table"),
            TableMapType map => new[] { Of(map), "table" }.OfType<string>(),
            _ => new[] { Of(type) }.OfType<string>(),
        };
        return names.Distinct().Take(MaxNames);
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

    /// <summary>The name of an instantiation with every combination of the types its arguments fit.</summary>
    private static IEnumerable<string> Instantiations(string name, Type? definition, List<Type> arguments)
    {
        if (definition == null) return [name];

        IEnumerable<IEnumerable<string>> combinations = [[]];
        foreach (var argument in arguments)
        {
            var fitting = Fitting(argument).ToList();
            combinations = combinations.SelectMany(combination => fitting.Select(fitted => combination.Append(fitted))).Take(MaxNames).ToList();
        }

        return combinations.Select(combination => WithArguments(name, combination)).OfType<string>();
    }
}
