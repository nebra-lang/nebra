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
    /// other types it fits into, such as <c>string?</c> for a <c>string</c>, the most specific one
    /// first and <c>any</c> last. One of the others that a base class or interface takes as a whole, such as
    /// <c>Dog | Cat</c> for <c>Animal</c>, comes before that. A name may appear more than once.
    /// </summary>
    public static IEnumerable<ExtensionMethodNode> Of(Type receiver, TypeTable types)
    {
        if (types.ExtendedTypes.Count == 0) yield break;

        var nearest = NearestTargets(receiver, types).ToList();
        var others = MostSpecificFirst(types.ExtendedTypes.Where(target => !nearest.Contains(target) && Takes(target, receiver, types)).ToList(), types).ToList();
        foreach (var target in nearest.Where(target => target.Extensions.Count > 0))
        {
            var closer = target == receiver ? [] : others.FindAll(other => Takes(target, other, types) && !Takes(other, target, types));
            others.RemoveAll(closer.Contains);
            foreach (var member in closer.Append(target).SelectMany(type => type.Extensions)) yield return member;
        }

        foreach (var member in others.SelectMany(target => target.Extensions)) yield return member;
    }

    /// <summary>The nearest extension member of <paramref name="receiver"/> called <paramref name="name"/>.</summary>
    public static ExtensionMethodNode? Find(Type receiver, string name, TypeTable types, ExtensionMemberKind kind = ExtensionMemberKind.Method) =>
        Of(receiver, types).FirstOrDefault(member => member.Kind == kind && member.Name.Name == name);

    /// <summary>
    /// Orders <paramref name="targets"/> so that one comes before all those that take its values as well. Among
    /// types that have nothing to do with each other their spelling decides, never the order they are declared in.
    /// </summary>
    private static IEnumerable<Type> MostSpecificFirst(List<Type> targets, TypeTable types)
    {
        if (targets.Count < 2) return targets;
        return targets.OrderBy(target => targets.Count(other => Takes(target, other, types)))
            .ThenBy(target => target.PortableKey, StringComparer.Ordinal).ThenBy(target => target.Key.Value, StringComparer.Ordinal);
    }

    private static IEnumerable<Type> NearestTargets(Type receiver, TypeTable types)
    {
        yield return receiver;

        var related = receiver switch
        {
            ClassType classType => Type.ClassChainOf(classType).Concat<Type>(Type.ImplementedInterfaces(classType)),
            ClassTableType { Class: var named } => named.InterfacesOfItself(),
            InterfaceType interfaceType => Type.BaseInterfacesOf(interfaceType).Prepend(interfaceType),
            TypeParameterType typeParameter => BoundsOf(typeParameter, types).SelectMany(bound => NearestTargets(bound, types)),
            _ => [],
        };
        foreach (var target in related)
        {
            if (target != receiver) yield return target;
            if (DefinitionOf(target) is { } definition && definition != target) yield return definition;
        }
    }

    private static IEnumerable<Type> BoundsOf(TypeParameterType typeParameter, TypeTable types)
    {
        foreach (var bound in typeParameter.ImplementsBounds.Prepend(typeParameter.ExtendsBound ?? TypID.Invalid))
        {
            if (types.GetByID(bound, out var type)) yield return type;
        }
    }

    /// <summary>Whether every value of <paramref name="type"/> is one of <paramref name="target"/>, such as the type an <c>extend</c> block names.</summary>
    public static bool Takes(Type target, Type type, TypeTable types)
    {
        if (target.ID == type.ID || target.Kind == TypeKind.PrimitiveAny) return true;
        if (type is UnionType members) return members.Types.All(member => Takes(target, member, types));
        if (target is UnionType union && union.Types.Any(member => Takes(member, type, types))) return true;

        return type switch
        {
            LiteralType literal => Takes(target, literal.BaseType, types),
            EnumType enumeration => Takes(target, enumeration.BaseType, types),
            TypeParameterType typeParameter => BoundsOf(typeParameter, types).Any(bound => Takes(target, bound, types)),
            _ => TakesPlain(target, type, types),
        };
    }

    private static bool TakesPlain(Type target, Type type, TypeTable types) => target switch
    {
        TableMapType { IsTable: true } => type is ClassType or ClassTableType or InterfaceType or StructType or TableArrayType or TableMapType,
        TableArrayType list => type is TableArrayType items && Takes(list.ElementType, items.ElementType, types),
        TableMapType map => TakesEntries(map, type, types),
        StructType shape => TakesFields(shape, type, types),
        FunctionType signature => type is FunctionType function && TakesFunction(signature, function, types),
        InterfaceType contract when type is StructType table => TakesTable(contract, table, types),
        ClassType or InterfaceType => NearestTargets(type, types).Any(candidate => IsInstanceTakenBy(target, candidate, types)),
        _ => type is FunctionType && target.Kind == TypeKind.PrimitiveFunction,
    };

    private static bool TakesEntries(TableMapType target, Type type, TypeTable types) => type switch
    {
        TableMapType { IsTable: false } entries => Takes(target.KeyType, entries.KeyType, types) && Takes(target.ValueType, entries.ValueType, types),
        TableArrayType list => Takes(target.KeyType, types.PrimNumber, types) && Takes(target.ValueType, list.ElementType, types),
        StructType { ElementType: null } table => Takes(target.KeyType, types.PrimString, types)
            && table.Fields.All(field => field.IsMeta || Takes(target.ValueType, field.Type, types)),
        _ => false,
    };

    /// <summary>
    /// Whether <paramref name="type"/> has every field of <paramref name="target"/>. It may have others, and lack one
    /// that may be <c>nil</c>.
    /// </summary>
    private static bool TakesFields(StructType target, Type type, TypeTable types)
    {
        if (type is not (StructType or ClassType or ClassTableType or InterfaceType)) return false;

        return target.Fields.All(field => HeldAs(field) is { } held ? Takes(field.Type, held, types) : !field.IsMeta && Takes(field.Type, types.PrimNil, types));

        Type? HeldAs(StructType.Field field)
        {
            var name = field.Name.Name;
            if (field.IsMeta) return (type as StructType)?.Fields.Find(candidate => candidate.IsMeta && candidate.Name.Name == name)?.Type;
            if (Type.ClassOf(type) is not { } classType) return Type.FieldTypeOf(type, name);
            if (classType.MembersNamed(name).FirstOrDefault() is { Visibility: not MemberVisibility.Public }) return null;
            if (type is ClassTableType) return classType.MembersNamed(name).FirstOrDefault(member => member.IsStatic)?.ValueType;
            return Type.FieldTypeOf(type, name) ?? Type.ClassChainOf(classType).Select(current => current.Getters.GetValueOrDefault(name)?.ReturnType).FirstOrDefault(result => result != null);
        }
    }

    /// <summary>Whether a table without a class has the fields of <paramref name="contract"/> and a function for each of its methods.</summary>
    private static bool TakesTable(InterfaceType contract, StructType table, TypeTable types)
    {
        var parts = Type.BaseInterfacesOf(contract).Prepend(contract).ToList();
        if (contract.IsContract && table.Fields.Any(field => !field.IsMeta && !parts.Exists(part => part.Fields.ContainsKey(field.Name.Name) || part.Methods.ContainsKey(field.Name.Name)))) return false;

        return parts.TrueForAll(part =>
            part.Fields.All(field => Takes(field.Value.Type, Type.FieldTypeOf(table, field.Key) ?? types.PrimNil, types))
            && part.Methods.Keys.All(method => Type.FieldTypeOf(table, method)?.Kind is TypeKind.Function or TypeKind.PrimitiveFunction or TypeKind.PrimitiveAny));
    }

    /// <summary>
    /// Whether <paramref name="function"/> can be called as <paramref name="target"/> says: it takes those arguments,
    /// may have further parameters that can be left out, and gives at least those values. The names do not matter.
    /// </summary>
    private static bool TakesFunction(FunctionType target, FunctionType function, TypeTable types)
    {
        if (function.Overloads.Count > 0) return function.Overloads.Any(overload => TakesFunction(target, overload, types));
        if (target.IsAsync != function.IsAsync) return false;

        for (var index = 0; index < function.ParamTypes.Count; index++)
        {
            var passed = index < target.ParamTypes.Count ? target.ParamTypes[index] : target.VarargType;
            if (passed == null ? !target.IsVararg && !function.DefaultParams.Contains(index) : !Takes(function.ParamTypes[index], passed, types)) return false;
        }

        var (expected, given) = (ValuesOf(target.ReturnType), ValuesOf(function.ReturnType));
        return expected.Select((value, index) => Takes(value, given.ElementAtOrDefault(index) ?? types.PrimNil, types)).All(fits => fits);
    }

    private static List<Type> ValuesOf(Type returned) => returned switch
    {
        TupleType tuple => tuple.Fields.Select(field => field.Type).ToList(),
        { Kind: TypeKind.PrimitiveNil } => [],
        _ => [returned],
    };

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
