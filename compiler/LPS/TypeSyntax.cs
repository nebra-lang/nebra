using Nebra.IR;

using Type = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>Writes types the way they are written in a source file, for code the language server generates.</summary>
public static class TypeSyntax
{
    /// <summary>The source of <paramref name="type"/>, or null when it has a part no annotation can express.</summary>
    public static string? Of(Type type)
    {
        return type switch
        {
            ClassType classType => Named(classType.Name, classType.ShownArguments),
            InterfaceType interfaceType => Named(interfaceType.Name, interfaceType.ShownArguments),
            EnumType enumType => enumType.Name,
            TypeParameterType parameter => parameter.Name,
            UnionType union => Union(union),
            FunctionType { Overloads.Count: > 0 } => null,
            FunctionType function => Function(function),
            TableArrayType array => Of(array.ElementType) is { } element ? Type.Grouped(array.ElementType, element) + "[]" : null,
            TableMapType { IsTable: true } or ClassTableType => "table",
            TableMapType map => Join([map.KeyType, map.ValueType]) is [var key, var value] ? $"{{ [{key}]: {value} }}" : null,
            TupleType tuple => Join(tuple.Fields.Select(field => field.Type)) is { } fields ? $"({string.Join(", ", fields)})" : null,
            VariadicType variadic => Of(variadic.ElementType) is { } element ? "..." + Type.Grouped(variadic.ElementType, element) : null,
            StructType structure => Structure(structure),
            LiteralType or SupertypeOf or KeyOfType or IndexedAccessType or UtilityType => Type.FormatComputed(type, member => Of(member) ?? "any"),
            _ => Primitive(type.Kind)
        };
    }

    /// <summary>The classes, interfaces and enums the source of <paramref name="type"/> names.</summary>
    public static IEnumerable<Type> NamedIn(Type type)
    {
        return PartsOf(type).Where(part => NameOf(part) != null);
    }

    /// <summary>The type parameters the source of <paramref name="type"/> names.</summary>
    public static IEnumerable<TypeParameterType> ParametersIn(Type type) => PartsOf(type).OfType<TypeParameterType>();

    /// <summary>The name of a class, interface or enum, or null for any other type.</summary>
    public static string? NameOf(Type type) => type switch
    {
        ClassType classType => classType.Name,
        InterfaceType interfaceType => interfaceType.Name,
        EnumType enumType => enumType.Name,
        _ => null
    };

    /// <summary>The type itself and every type written inside of it.</summary>
    private static IEnumerable<Type> PartsOf(Type type)
    {
        IEnumerable<Type> parts = type switch
        {
            ClassType classType => classType.ShownArguments,
            InterfaceType interfaceType => interfaceType.ShownArguments,
            UnionType union => union.Types,
            FunctionType function => function.ParamTypes.Append(function.ReturnType),
            TableArrayType array => [array.ElementType],
            TableMapType map => [map.KeyType, map.ValueType],
            TupleType tuple => tuple.Fields.Select(field => field.Type),
            VariadicType variadic => [variadic.ElementType],
            StructType structure => structure.Fields.Select(field => field.Type).Concat(structure.ElementType == null ? [] : [structure.ElementType]),
            SupertypeOf wildcard => [wildcard.Bound],
            KeyOfType keyOf => [keyOf.Target],
            IndexedAccessType indexed => [indexed.Target, indexed.Index],
            UtilityType utility => utility.Keys == null ? [utility.Target] : [utility.Target, utility.Keys],
            _ => []
        };
        return parts.SelectMany(PartsOf).Prepend(type);
    }

    private static List<string>? Join(IEnumerable<Type> types)
    {
        var parts = types.Select(Of).ToList();
        return parts.Contains(null) ? null : parts.OfType<string>().ToList();
    }

    private static string? Named(string name, IReadOnlyList<Type> arguments)
    {
        return Join(arguments) is { } parts ? parts.Count == 0 ? name : $"{name}<{string.Join(", ", parts)}>" : null;
    }

    private static string? Union(UnionType union)
    {
        var others = union.Types.Where(member => member.Kind != TypeKind.PrimitiveNil).ToList();
        if (others.Count == 1 && union.Types.Count == 2 && others[0] is not VariadicType)
            return Of(others[0]) is { } single ? Type.Grouped(others[0], single) + "?" : null;

        return Join(union.Types) is { } parts ? string.Join(" | ", parts.Zip(union.Types, (part, member) => Type.Grouped(member, part)).Distinct()) : null;
    }

    private static string? Function(FunctionType function)
    {
        if (function.IsAsync || function.IsVararg || function.Predicate != null) return null;
        if (function.DefaultParams.Any(index => !IsNullable(function.ParamTypes[index]))) return null;
        return Join(function.ParamTypes.Append(function.ReturnType)) is { } parts ? $"({string.Join(", ", parts.SkipLast(1))}) -> {parts[^1]}" : null;
    }

    private static string? Structure(StructType structure)
    {
        if (structure.ElementType != null) return null;
        if (structure.Fields.Count == 0) return "{}";
        if (Join(structure.Fields.Select(field => field.Type)) is not { } types) return null;

        var fields = structure.Fields.Zip(types, (field, type) => $"{(field.IsMeta ? "meta " : "")}{Type.FieldLabel(field.Name.Name)}: {type}");
        return $"{{ {string.Join(", ", fields)} }}";
    }

    private static bool IsNullable(Type type) =>
        type.Kind is TypeKind.PrimitiveNil or TypeKind.PrimitiveAny || type is UnionType union && union.Types.Any(IsNullable);

    private static string? Primitive(TypeKind kind) => kind switch
    {
        TypeKind.PrimitiveNil => "nil",
        TypeKind.PrimitiveAny => "any",
        TypeKind.PrimitiveNumber => "number",
        TypeKind.PrimitiveBool => "boolean",
        TypeKind.PrimitiveString => "string",
        TypeKind.PrimitiveFunction => "function",
        TypeKind.PrimitiveThread => "thread",
        TypeKind.PrimitiveUserdata => "userdata",
        TypeKind.PrimitiveNever => "never",
        _ => null
    };
}
