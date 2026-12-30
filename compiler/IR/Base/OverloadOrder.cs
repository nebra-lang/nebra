namespace Nebra.IR;

/// <summary>
/// The order in which overloads are tried. The compiler and the dispatcher a build contains take the
/// first overload the arguments fit, so both have to go by the same order to pick the same one.
/// </summary>
public static class OverloadOrder
{
    /// <summary>
    /// <paramref name="overloads"/> with the closer ones first: parameter by parameter from the left,
    /// a subclass comes before the class it extends, a literal before an enum and both before their
    /// base type, and a type before a union holding it or <c>any</c>. Of two that agree so far the
    /// one with fewer parameters is first. Those taking any number of arguments are last. The type of their
    /// <c>...</c> stands for every parameter behind the written ones, and of two that agree in all the
    /// one with more parameters in front is first. The order of declaration decides what is left.
    /// </summary>
    public static List<T> Sort<T>(IEnumerable<T> overloads, Func<T, FunctionType> functionOf, Func<T, bool> hasSelf)
    {
        return overloads
            .Select(overload => (Overload: overload, Function: functionOf(overload), Specificities: Specificities(functionOf(overload), hasSelf(overload))))
            .OrderBy(entry => entry.Function.IsVararg)
            .ThenByDescending(entry => entry, Comparer<(T, FunctionType Function, List<int> Specificities)>.Create((left, right) =>
                left.Function.IsVararg && right.Function.IsVararg ? CompareVarargs(left.Specificities, right.Specificities) : Compare(left.Specificities, right.Specificities)))
            .Select(entry => entry.Overload)
            .ToList();
    }

    /// <summary>How close the type of each parameter is, that of <c>...</c> being the last one.</summary>
    private static List<int> Specificities(FunctionType function, bool hasSelf)
    {
        var parameters = function.ParamTypes.Skip(hasSelf ? 1 : 0).Select(SpecificityOf);
        return (function.IsVararg ? parameters.Append(function.VarargType is { } type ? SpecificityOf(type) : 0) : parameters).ToList();
    }

    private static int CompareVarargs(List<int> left, List<int> right)
    {
        var count = Math.Max(left.Count, right.Count);
        var result = Compare(Filled(left), Filled(right));
        return result != 0 ? result : left.Count.CompareTo(right.Count);

        List<int> Filled(List<int> specificities) => [.. specificities, .. Enumerable.Repeat(specificities[^1], count - specificities.Count)];
    }

    private static int Compare(List<int> left, List<int> right)
    {
        for (var i = 0; i < left.Count && i < right.Count; i++)
        {
            if (left[i] != right[i]) return left[i].CompareTo(right[i]);
        }

        return right.Count.CompareTo(left.Count);
    }

    private static int SpecificityOf(Type type) => type switch
    {
        ClassType classType => 20 + Type.ClassChainOf(classType).Count(),
        InterfaceType interfaceType => 6 + Math.Min(Type.BaseInterfacesOf(interfaceType).Count(), 10),
        UnionType union => union.Types.Where(member => member.Kind != TypeKind.PrimitiveNil).Select(SpecificityOf).DefaultIfEmpty(0).Min() - 1,
        LiteralType => 7,
        EnumType or KeyOfType => 5,
        _ when type.Kind is TypeKind.PrimitiveAny or TypeKind.TypeParameter => 0,
        TableMapType { IsTable: true } => 1,
        _ => 3,
    };
}
