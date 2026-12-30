namespace Nebra.IR;

/// <summary>
/// Tells the overloads of a function or method apart by their parameter types. Every overload of a
/// name that has several is emitted as its own Lua function, see <see cref="OverloadNames"/>, so a
/// call whose overload is known at compile time reaches it directly, while the plain name keeps a
/// dispatcher that picks the overload from the arguments at runtime.
/// </summary>
public static class OverloadSignature
{
    /// <summary>
    /// The name of the Lua function holding the overload <paramref name="function"/> of
    /// <paramref name="name"/>, such as <c>put__number</c> or <c>draw__Vector2_string</c>, where
    /// nothing else has that name. The implicit <c>self</c> of an instance method is not part of it.
    /// </summary>
    public static string VariantName(string name, FunctionType function, bool hasSelf) =>
        name + "__" + Suffix(function, hasSelf);

    /// <summary>
    /// The parameter types of <paramref name="function"/> written as an identifier. Different types
    /// may read the same: <c>"a"</c> and <c>"b"</c> are both a <c>literal</c>, and two modules can
    /// each have an <c>Item</c>.
    /// </summary>
    public static string Suffix(FunctionType function, bool hasSelf)
    {
        var parameters = function.ParamTypes.Skip(hasSelf ? 1 : 0).Select(TypeName).ToList();
        if (function.IsVararg) parameters.Add("varargs");
        return parameters.Count == 0 ? "none" : string.Join("_", parameters);
    }

    /// <summary>
    /// The parameter types of <paramref name="function"/> as far as generated code can tell them
    /// apart: two overloads of the same key take the same arguments at runtime, where a function
    /// does not show its signature, a table not its fields and an object of a generic class not its
    /// type arguments.
    /// </summary>
    public static string Key(FunctionType function, bool hasSelf) => Key(function, hasSelf, NameById);

    /// <summary>
    /// The key of <paramref name="function"/> with <paramref name="nameOf"/> naming the declared types in it,
    /// to compare functions of two compilations, where ids mean nothing.
    /// </summary>
    public static string Key(FunctionType function, bool hasSelf, Func<TypID, string> nameOf)
    {
        var parameters = KeysOfParameters(function, hasSelf, nameOf);
        return string.Join(", ", function.IsVararg ? parameters.Append(function.VarargType is { Kind: not TypeKind.PrimitiveAny } type ? "..." + KeyOf(type, nameOf) : "...") : parameters);
    }

    private static IEnumerable<string> KeysOfParameters(FunctionType function, bool hasSelf, Func<TypID, string> nameOf) =>
        function.ParamTypes.Skip(hasSelf ? 1 : 0).Select(parameter => KeyOf(parameter, nameOf));

    /// <summary>
    /// The position of the one among <paramref name="inherited"/> that <paramref name="method"/> takes the place of, or
    /// <c>null</c> when it is a further overload: the one of the same <see cref="Key(FunctionType, bool)"/>. A method that
    /// <paramref name="isOverride"/> may also replace the only one with optional parameters added, and one with other varargs.
    /// </summary>
    public static int? Replaced(FunctionType method, bool isOverride, IReadOnlyList<FunctionType> inherited, bool hasSelf)
    {
        var key = Key(method, hasSelf);
        var positions = Enumerable.Range(0, inherited.Count).ToList();
        if (positions.FindIndex(position => Key(inherited[position], hasSelf) == key) is >= 0 and var same) return same;
        if (!isOverride) return null;
        if (inherited is [var only] && AddsOptionalParameters(method, only, hasSelf)) return 0;

        return positions.FindAll(position => DiffersInVarargs(method, inherited[position], hasSelf)) is [var alike] ? alike : null;
    }

    /// <summary>Whether <paramref name="method"/> and <paramref name="other"/> both take any number of arguments behind the same parameters, which may be of other types.</summary>
    public static bool DiffersInVarargs(FunctionType method, FunctionType other, bool hasSelf) =>
        method.IsVararg && other.IsVararg && KeysOfParameters(method, hasSelf, NameById).SequenceEqual(KeysOfParameters(other, hasSelf, NameById));

    /// <summary>
    /// Whether <paramref name="method"/> takes the parameters of <paramref name="inherited"/>
    /// followed by ones a call may leave out, and so every call <paramref name="inherited"/> takes.
    /// </summary>
    public static bool AddsOptionalParameters(FunctionType method, FunctionType inherited, bool hasSelf)
    {
        var shared = inherited.ParamTypes.Count;
        if (inherited.IsVararg || method.ParamTypes.Count < shared || method.MinParamCount > shared || !TakesCallbackOf(method, inherited)) return false;

        return method.ParamTypes.Zip(inherited.ParamTypes).Skip(hasSelf ? 1 : 0).All(pair => KeyOf(pair.First, NameById) == KeyOf(pair.Second, NameById));
    }

    /// <summary>
    /// Whether an async <paramref name="function"/> called as <paramref name="expected"/> finds the callback for its result
    /// in place: a caller puts it behind the parameters it knows, and varargs recognize it wherever it is.
    /// </summary>
    public static bool TakesCallbackOf(FunctionType function, FunctionType expected, int receivers = 0)
    {
        if (!function.IsAsync || !expected.IsAsync) return true;

        var passed = expected.ParamTypes.Count + receivers;
        return function.IsVararg ? function.ParamTypes.Count <= passed : !expected.IsVararg && function.ParamTypes.Count == passed;
    }

    /// <summary>
    /// Whether <paramref name="classType"/> declares an <c>override</c> of <paramref name="name"/> with more parameters
    /// than the one method of that name its base class has. It takes the place of that one all the same.
    /// </summary>
    public static bool ExtendsInherited(ClassType classType, string name, bool isStatic)
    {
        if (classType.BaseClass == null || !classType.OverridingMethods.Any(method => method.Name == name && method.IsStatic == isStatic)) return false;
        if (VisibleOverloads(classType.BaseClass, name, isStatic) is not [{ Function: var inherited }]) return false;

        var functions = OverloadNames.Declared(classType, isStatic)[name];
        return functions.Index().Any(method => classType.OverridingMethods.Contains((name, isStatic, method.Index)) && AddsOptionalParameters(method.Item, inherited, !isStatic));
    }

    /// <summary>
    /// The overloads of the instance or static method <paramref name="name"/> that
    /// <paramref name="classType"/> declares or inherits, each with the class declaring it. The
    /// overloads a class declares come before those it inherits, but one that replaces another has its place, see <see cref="Replaced"/>.
    /// </summary>
    public static List<VisibleOverload> VisibleOverloads(ClassType classType, string name, bool isStatic)
    {
        var overloads = new List<VisibleOverload>();
        foreach (var current in Type.ClassChainOf(classType).Reverse())
        {
            if (!OverloadNames.Declared(current, isStatic).TryGetValue(name, out var functions)) continue;

            var inherited = overloads.ConvertAll(overload => overload.Function);
            var added = new List<VisibleOverload>();
            foreach (var (index, function) in functions.Index())
            {
                var overload = new VisibleOverload(current, function, index, null);
                var isOverride = current.OverridingMethods.Contains((name, isStatic, index));
                if (inherited.Count > 0 && Replaced(function, isOverride, inherited, !isStatic) is { } position && overloads[position].Owner != current) overloads[position] = overload;
                else added.Add(overload);
            }

            overloads.InsertRange(0, added);
        }

        return overloads.ConvertAll(overload => overload with { LuaName = OverloadNames.Of(classType, overload.Owner, name, overload.Index, isStatic) });
    }

    private static string NameById(TypID id) => "#" + id.Value;

    private static string KeyOf(Type type, Func<TypID, string> nameOf) => type switch
    {
        ClassType classType => nameOf(classType.Definition.ID),
        InterfaceType interfaceType => nameOf(interfaceType.Definition.ID),
        EnumType enumType => nameOf(enumType.ID),
        LiteralType literal => literal.Value.Text,
        TypeParameterType { BelongsToFunction: true } own => $"<{own.Index} {(own.ExtendsBound is { } extended ? nameOf(extended) : "")} {string.Join(" ", own.ImplementsBounds.Select(nameOf))}>",
        TypeParameterType ofType => ofType.Name,
        TableArrayType array => KeyOf(array.ElementType, nameOf) + "[]",
        UnionType union => "(" + string.Join(" | ", union.Types.Select(member => KeyOf(member, nameOf)).Order(StringComparer.Ordinal)) + ")",
        FunctionType => nameof(TypeKind.PrimitiveFunction),
        _ => type.Kind.ToString(),
    };

    private static string TypeName(Type type)
    {
        var name = type switch
        {
            ClassType classType => classType.Name,
            InterfaceType interfaceType => interfaceType.Name,
            EnumType enumType => enumType.Name,
            TypeParameterType typeParameter => typeParameter.Name,
            TableArrayType array => TypeName(array.ElementType) + "_array",
            TableMapType => "map",
            UnionType union when union.Types.Any(member => member.Kind == TypeKind.PrimitiveNil) =>
                string.Join("_", union.Types.Where(member => member.Kind != TypeKind.PrimitiveNil).Select(TypeName)) + "_opt",
            UnionType union => string.Join("_or_", union.Types.Select(TypeName)),
            FunctionType => "function",
            _ => type.Kind switch
            {
                TypeKind.PrimitiveNil => "nil",
                TypeKind.PrimitiveAny => "any",
                TypeKind.PrimitiveNumber => "number",
                TypeKind.PrimitiveBool => "boolean",
                TypeKind.PrimitiveString => "string",
                TypeKind.PrimitiveFunction => "function",
                TypeKind.PrimitiveThread => "thread",
                TypeKind.PrimitiveUserdata => "userdata",
                _ => type.Kind.ToString().ToLowerInvariant(),
            },
        };
        return new string(name.Select(character => char.IsLetterOrDigit(character) ? character : '_').ToArray());
    }
}

/// <summary>
/// An overload of a method a class has, the class declaring it, its place among those of that class,
/// and the name of its Lua function; <c>null</c> for one that has the plain name of the method.
/// </summary>
public readonly record struct VisibleOverload(ClassType Owner, FunctionType Function, int Index, string? LuaName);
