namespace Nebra.IR;

/// <summary>Compares types by the values generated code sees at runtime.</summary>
public static class RuntimeValues
{
    /// <summary>
    /// Whether a value may pass the runtime tests for both types. Unrelated classes, other literals
    /// and values Lua has different types for keep them apart, the fields of a table do not.
    /// </summary>
    public static bool MayShare(Type first, Type second) =>
        MembersOf(first).Any(one => MembersOf(second).Any(other => MayBeSame(one, other)));

    /// <summary>Whether every value that passes for <paramref name="type"/> passes the runtime test for <paramref name="other"/> as well.</summary>
    public static bool IsWithin(Type type, Type other) =>
        TakesAnything(other) || MembersOf(type).All(one => MembersOf(other).Any(another => Includes(another, one)));

    /// <summary>
    /// Whether some value other than <c>nil</c> certainly passes for both types, as every value of one of their members does
    /// for a member of the other. Two types that a class nobody may have written could belong to do not count.
    /// </summary>
    public static bool Overlap(Type first, Type second)
    {
        return ValuesWithoutNil(first).Any(one => ValuesWithoutNil(second).Any(other => IsWithin(one, other) || IsWithin(other, one)));

        static IEnumerable<Type> ValuesWithoutNil(Type type) => MembersOf(type).Where(member => member.Kind is not (TypeKind.PrimitiveNil or TypeKind.TypeParameter));
    }

    /// <summary>
    /// Whether only the value of an argument tells <paramref name="type"/> from
    /// <paramref name="other"/>: both take a string, a number or a boolean, and the first only certain ones.
    /// </summary>
    public static bool NeedsValueTest(Type type, Type other)
    {
        if (type.ID == other.ID) return false;

        var certain = MembersOf(type).Where(member => member is LiteralType or EnumType or KeyOfType).Select(LuaTypeOf).ToHashSet();
        return certain.Count > 0 && MembersOf(other).Any(member => LuaTypeOf(member) is not { } name || certain.Contains(name));
    }

    /// <summary>Whether every value passes for <paramref name="type"/>, as nothing about it can be tested.</summary>
    public static bool TakesAnything(Type type) => MembersOf(type).Any(member => LuaTypeOf(member) == null);

    /// <summary>Whether <c>type</c> may return <paramref name="name"/> for a value of <paramref name="type"/>.</summary>
    public static bool MayBe(Type type, string name) => MembersOf(type).Any(member => LuaTypeOf(member) is not { } own || own == name);

    /// <summary>
    /// Whether <paramref name="type"/> is a list or a map, which no object of a class fits although
    /// both are tables.
    /// </summary>
    public static bool IsPlainTable(Type type) => type is TableArrayType or TableMapType { IsTable: false };

    /// <summary>Whether an object of the class or interface <paramref name="described"/> lacks a field of <paramref name="shape"/>.</summary>
    public static bool LacksFieldsOf(Type described, StructType shape) => shape.Fields.Any(field => !MayBe(field.Type, "nil") && described switch
    {
        ClassType classType => !classType.MembersNamed(field.Name.Name).Any(),
        InterfaceType contract => !Type.BaseInterfacesOf(contract).Prepend(contract).Any(current => current.OwnMembersNamed(field.Name.Name).Any()),
        _ => false,
    });

    /// <summary>The types <paramref name="type"/> is a union of, or itself.</summary>
    public static IEnumerable<Type> MembersOf(Type type) => type is UnionType union ? union.Types.SelectMany(MembersOf) : [type];

    /// <summary>What <c>type</c> returns for every value of <paramref name="type"/>, or <c>null</c> if that is not one answer.</summary>
    public static string? LuaTypeOf(Type type) => type switch
    {
        LiteralType literal => LuaTypeOf(literal.BaseType),
        EnumType enumeration => LuaTypeOf(enumeration.BaseType),
        KeyOfType => "string",
        ClassType { NearestIsTemplate: not null } or InterfaceType { IsTemplate: not null } => null,
        _ => type.Kind switch
        {
            TypeKind.PrimitiveNil => "nil",
            TypeKind.PrimitiveNumber => "number",
            TypeKind.PrimitiveString => "string",
            TypeKind.PrimitiveBool => "boolean",
            TypeKind.PrimitiveThread => "thread",
            TypeKind.PrimitiveUserdata => "userdata",
            TypeKind.Function or TypeKind.PrimitiveFunction => "function",
            TypeKind.Class or TypeKind.ClassTable or TypeKind.Interface or TypeKind.TableArray or TypeKind.TableMap or TypeKind.Struct or TypeKind.Tuple => "table",
            _ => null,
        },
    };

    /// <summary>The names <paramref name="keys"/> stands for, or <c>null</c> where they are not known.</summary>
    public static List<string>? NamesOf(KeyOfType keys) => Type.PublicFieldNamesOf(keys.Target);

    private static bool MayBeSame(Type first, Type second)
    {
        if (LuaTypeOf(first) is not { } name || LuaTypeOf(second) is not { } other) return true;
        if (name != other) return false;

        return (first, second) switch
        {
            (ClassType one, ClassType another) => Extends(one, another) || Extends(another, one),
            _ => ValuesOf(first) is not { } values || ValuesOf(second) is not { } others || values.Intersect(others).Any(),
        };
    }

    private static bool Includes(Type type, Type included)
    {
        if (type.ID == included.ID) return true;
        if (LuaTypeOf(included) is not { } name || LuaTypeOf(type) != name) return false;

        return (type, included) switch
        {
            (ClassType baseClass, ClassType classType) => Extends(classType, baseClass),
            (InterfaceType { IsContract: false } contract, ClassType classType) => Type.ImplementedInterfaces(classType).Any(implemented => implemented.Definition == contract.Definition),
            _ => type.Kind is TypeKind.PrimitiveString or TypeKind.PrimitiveNumber or TypeKind.PrimitiveBool or TypeKind.PrimitiveFunction or TypeKind.Function,
        };
    }

    private static bool Extends(ClassType classType, ClassType baseClass) =>
        Type.ClassChainOf(classType).Any(current => current.Definition == baseClass.Definition);

    private static IEnumerable<LiteralValue>? ValuesOf(Type type) => type switch
    {
        LiteralType literal => [literal.Value],
        KeyOfType keys => NamesOf(keys)?.Select(LiteralValue.Of),
        _ => null,
    };
}
