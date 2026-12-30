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
    public static string Key(FunctionType function, bool hasSelf)
    {
        var parameters = function.ParamTypes.Skip(hasSelf ? 1 : 0).Select(KeyOf);
        return string.Join(", ", function.IsVararg ? parameters.Append("...") : parameters);
    }

    /// <summary>
    /// Whether <paramref name="method"/> takes the parameters of <paramref name="inherited"/>
    /// followed by optional ones, which makes a dispatcher prefer it wherever both fit. A variadic
    /// tail or an extra parameter without a type makes the dispatcher try the inherited one first.
    /// </summary>
    public static bool AddsOptionalParameters(FunctionType method, FunctionType inherited, bool hasSelf)
    {
        var shared = inherited.ParamTypes.Count;
        if (method.IsVararg || inherited.IsVararg || method.ParamTypes.Count <= shared || method.MinParamCount > shared) return false;
        if (method.ParamTypes.Skip(shared).Any(IsUntyped)) return false;

        return method.ParamTypes.Zip(inherited.ParamTypes).Skip(hasSelf ? 1 : 0).All(pair => KeyOf(pair.First) == KeyOf(pair.Second));
    }

    private static bool IsUntyped(Type type) =>
        type.Kind == TypeKind.PrimitiveAny || type is UnionType union && union.Types.Any(IsUntyped);

    /// <summary>
    /// The overloads of the instance or static method <paramref name="name"/> that
    /// <paramref name="classType"/> declares or inherits, each with the class declaring it. The
    /// overloads a class declares hide those of the same parameter types it inherits.
    /// </summary>
    public static List<VisibleOverload> VisibleOverloads(ClassType classType, string name, bool isStatic)
    {
        var overloads = new List<VisibleOverload>();
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        foreach (var current in Type.ClassChainOf(classType))
        {
            if (!OverloadNames.Declared(current, isStatic).TryGetValue(name, out var functions)) continue;

            var visible = Enumerable.Range(0, functions.Count).Where(index => !hidden.Contains(Key(functions[index], !isStatic))).ToList();
            overloads.AddRange(visible.Select(index => new VisibleOverload(current, functions[index], OverloadNames.Of(current, name, index, isStatic))));
            hidden.UnionWith(functions.Select(function => Key(function, !isStatic)));
        }

        return overloads;
    }

    private static string KeyOf(Type type) => type switch
    {
        ClassType classType => "#" + classType.Definition.ID.Value,
        InterfaceType interfaceType => "#" + interfaceType.Definition.ID.Value,
        EnumType enumType => "#" + enumType.ID.Value,
        LiteralType literal => literal.Value.Text,
        TypeParameterType { BelongsToFunction: true } own => $"<{own.Index} {own.ExtendsBound?.Value} {string.Join(" ", own.ImplementsBounds.Select(bound => bound.Value))}>",
        TypeParameterType ofType => ofType.Name,
        TableArrayType array => KeyOf(array.ElementType) + "[]",
        UnionType union => "(" + string.Join(" | ", union.Types.Select(KeyOf).Order(StringComparer.Ordinal)) + ")",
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
/// An overload of a method a class has, the class declaring it, and the name of its Lua function;
/// <c>null</c> for one that has the plain name of the method.
/// </summary>
public readonly record struct VisibleOverload(ClassType Owner, FunctionType Function, string? LuaName);
