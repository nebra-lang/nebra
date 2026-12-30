namespace Nebra.IR;

/// <summary>
/// Finds the members <c>extend</c> blocks add to a type. Shared by type inference and the
/// language server.
/// </summary>
public static class TypeExtensions
{
    /// <summary>
    /// The extension members that apply to a value of type <paramref name="receiver"/>, nearest
    /// first: those of the type itself, of its base classes and interfaces, and then those of the
    /// types it fits into, such as <c>string?</c> for a <c>string</c>, with <c>any</c> last. A name
    /// may appear more than once.
    /// </summary>
    public static IEnumerable<ExtensionMethodNode> Of(Type receiver, TypeTable types)
    {
        if (types.ExtendedTypes.Count == 0) yield break;

        var nearest = NearestTargets(receiver, types).ToList();
        foreach (var member in nearest.SelectMany(target => target.Extensions)) yield return member;

        var wider = types.ExtendedTypes.Where(target => !nearest.Contains(target) && Takes(target, receiver, types))
            .OrderBy(target => target.Kind == TypeKind.PrimitiveAny);
        foreach (var member in wider.SelectMany(target => target.Extensions)) yield return member;
    }

    /// <summary>The nearest extension member of <paramref name="receiver"/> called <paramref name="name"/>.</summary>
    public static ExtensionMethodNode? Find(Type receiver, string name, TypeTable types, ExtensionMemberKind kind = ExtensionMemberKind.Method) =>
        Of(receiver, types).FirstOrDefault(member => member.Kind == kind && member.Name.Name == name);

    private static IEnumerable<Type> NearestTargets(Type receiver, TypeTable types)
    {
        yield return receiver;
        if (receiver is FunctionType) yield return types.PrimFunction;

        var related = receiver switch
        {
            ClassType classType => Type.ClassChainOf(classType).Concat<Type>(Type.ImplementedInterfaces(classType)),
            InterfaceType interfaceType => Type.BaseInterfacesOf(interfaceType).Prepend(interfaceType),
            _ => [],
        };
        foreach (var target in related)
        {
            if (target != receiver) yield return target;
            if (DefinitionOf(target) is { } definition && definition != target) yield return definition;
        }
    }

    /// <summary>Whether every value of <paramref name="type"/> is one of <paramref name="target"/>, the type an <c>extend</c> block names.</summary>
    private static bool Takes(Type target, Type type, TypeTable types)
    {
        if (target.ID == type.ID || target.Kind == TypeKind.PrimitiveAny) return true;
        if (type is UnionType members) return members.Types.All(member => Takes(target, member, types));

        return target switch
        {
            UnionType union => union.Types.Any(member => Takes(member, type, types)),
            TableArrayType list => type is TableArrayType items && Takes(list.ElementType, items.ElementType, types),
            TableMapType map => type is TableMapType entries && Takes(map.KeyType, entries.KeyType, types) && Takes(map.ValueType, entries.ValueType, types),
            ClassType or InterfaceType => NearestTargets(type, types).Any(candidate => IsInstanceTakenBy(target, candidate, types)),
            _ => type is FunctionType && target.Kind == TypeKind.PrimitiveFunction,
        };
    }

    private static bool IsInstanceTakenBy(Type target, Type candidate, TypeTable types)
    {
        if (target.ID == candidate.ID) return true;
        if (DefinitionOf(target) is not { } definition || definition != DefinitionOf(candidate)) return false;

        var expected = ArgumentsOf(target);
        var given = ArgumentsOf(candidate);
        return expected.Count == given.Count && expected.Zip(given).All(pair => Takes(pair.First, pair.Second, types));
    }

    private static Type? DefinitionOf(Type type) => type switch
    {
        ClassType classType => classType.Definition,
        InterfaceType interfaceType => interfaceType.Definition,
        _ => null,
    };

    private static List<Type> ArgumentsOf(Type type) => type switch
    {
        ClassType classType => classType.TypeArguments,
        InterfaceType interfaceType => interfaceType.TypeArguments,
        _ => [],
    };
}
