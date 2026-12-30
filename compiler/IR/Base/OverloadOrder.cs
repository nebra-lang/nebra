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
    /// one with fewer parameters is first. Those taking any number of arguments are last, and of two
    /// that agree so far the one with more parameters in front is first, as the other takes all its
    /// calls too. The order of declaration decides what is left.
    /// </summary>
    public static List<T> Sort<T>(IEnumerable<T> overloads, Func<T, FunctionType> functionOf, Func<T, bool> hasSelf)
    {
        return overloads
            .Select(overload => (Overload: overload, Function: functionOf(overload), Specificities: Specificities(functionOf(overload), hasSelf(overload))))
            .OrderBy(entry => entry.Function.IsVararg)
            .ThenByDescending(entry => entry, Comparer<(T, FunctionType Function, List<int> Specificities)>.Create((left, right) =>
                Compare(left.Specificities, right.Specificities, left.Function.IsVararg && right.Function.IsVararg)))
            .Select(entry => entry.Overload)
            .ToList();
    }

    private static List<int> Specificities(FunctionType function, bool hasSelf) =>
        function.ParamTypes.Skip(hasSelf ? 1 : 0).Select(SpecificityOf).ToList();

    private static int Compare(List<int> left, List<int> right, bool areVararg)
    {
        for (var i = 0; i < left.Count && i < right.Count; i++)
        {
            if (left[i] != right[i]) return left[i].CompareTo(right[i]);
        }

        return areVararg ? left.Count.CompareTo(right.Count) : right.Count.CompareTo(left.Count);
    }

    private static int SpecificityOf(Type type) => type switch
    {
        ClassType classType => 20 + Type.ClassChainOf(classType).Count(),
        InterfaceType interfaceType => 6 + Math.Min(Type.BaseInterfacesOf(interfaceType).Count(), 10),
        UnionType union => union.Types.Where(member => member.Kind != TypeKind.PrimitiveNil).Select(SpecificityOf).DefaultIfEmpty(0).Min() - 1,
        LiteralType => 7,
        EnumType or KeyOfType => 5,
        _ when type.Kind is TypeKind.PrimitiveAny or TypeKind.TypeParameter => 0,
        _ => 3,
    };
}
