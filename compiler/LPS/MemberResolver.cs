using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>
/// Finds the type, the signature and the owner of a member of a type, following base classes,
/// implemented and extended interfaces, and extension blocks.
/// </summary>
public static class MemberResolver
{
    /// <summary>
    /// Returns the type a use of the member <paramref name="memberName"/> of
    /// <paramref name="receiverType"/> produces: a field's type, a getter's result, a method's
    /// return type. Null when the type has no such member.
    /// </summary>
    public static Type? FindType(Type receiverType, string memberName, TypeTable types)
    {
        var extension = FindExtension(receiverType, memberName, types)?.ReturnType;
        if (extension != null && Type.MethodLibraryOf(WithoutNil(receiverType)) != null) return extension;
        if (WithoutNil(receiverType) is StructType structType) return structType.Fields.Find(field => field.Name.Name == memberName)?.Type ?? extension;

        foreach (var owner in MemberOwners(receiverType))
        {
            switch (owner)
            {
                case ClassType classType when classType.InstanceFields.TryGetValue(memberName, out var field):
                    return field.Type;
                case ClassType classType when classType.Getters.TryGetValue(memberName, out var getter):
                    return getter.ReturnType;
                case ClassType classType when classType.Methods.TryGetValue(memberName, out var method):
                    return method.ReturnType;
                case ClassType classType when classType.StaticMethods.TryGetValue(memberName, out var staticMethod):
                    return staticMethod.ReturnType;
                case InterfaceType interfaceType when interfaceType.Fields.TryGetValue(memberName, out var interfaceField):
                    return interfaceField.Type;
                case InterfaceType interfaceType when interfaceType.Methods.TryGetValue(memberName, out var interfaceMethod):
                    return interfaceMethod.ReturnType;
            }
        }

        return extension;
    }

    /// <summary>
    /// Returns the signature of the method <paramref name="memberName"/> of
    /// <paramref name="receiverType"/> as a call of it is written, or null when it has no such method.
    /// </summary>
    public static FunctionType? FindMethod(Type receiverType, string memberName, TypeTable types)
    {
        var extension = FindExtension(receiverType, memberName, types);
        if (extension != null && Type.MethodLibraryOf(WithoutNil(receiverType)) != null) return extension;

        foreach (var owner in MemberOwners(receiverType))
        {
            switch (owner)
            {
                case ClassType classType when classType.Methods.TryGetValue(memberName, out var method):
                    return method;
                case ClassType classType when classType.StaticMethods.TryGetValue(memberName, out var staticMethod):
                    return staticMethod;
                case InterfaceType interfaceType when interfaceType.Methods.TryGetValue(memberName, out var interfaceMethod):
                    return owner == Type.MethodLibraryOf(WithoutNil(receiverType)) ? interfaceMethod.WithoutReceiver() : interfaceMethod;
            }
        }

        return extension;
    }

    /// <summary>
    /// The signature of a method or getter an <c>extend</c> block adds. A type has its own members
    /// before those, but the functions of the string library only after them.
    /// </summary>
    private static FunctionType? FindExtension(Type receiverType, string memberName, TypeTable types)
    {
        var receiver = WithoutNil(receiverType);
        return (TypeExtensions.Find(receiver, memberName, types) ?? TypeExtensions.Find(receiver, memberName, types, ExtensionMemberKind.Getter))?.Signature;
    }

    /// <summary>
    /// Returns the type that declares the member <paramref name="memberName"/> of
    /// <paramref name="receiverType"/>: the receiver itself, a base class or an interface,
    /// nearest first. Null when none of them has the member.
    /// </summary>
    public static Type? FindOwner(Type receiverType, string memberName)
    {
        return MemberOwners(receiverType).FirstOrDefault(owner => Declares(owner, memberName));
    }

    private static bool Declares(Type owner, string memberName)
    {
        return owner switch
        {
            ClassType classType => classType.InstanceFields.ContainsKey(memberName)
                || classType.Methods.ContainsKey(memberName)
                || classType.StaticMethods.ContainsKey(memberName)
                || classType.Getters.ContainsKey(memberName)
                || classType.Setters.ContainsKey(memberName),
            InterfaceType interfaceType => interfaceType.Fields.ContainsKey(memberName)
                || interfaceType.Methods.ContainsKey(memberName),
            _ => false
        };
    }

    /// <summary>
    /// Enumerates the types that can contribute a member to <paramref name="type"/>, nearest
    /// first: the type itself, its base classes, then every interface it implements or extends.
    /// </summary>
    private static IEnumerable<Type> MemberOwners(Type type)
    {
        var target = WithoutNil(type);

        if (Type.ClassOf(target) is { } classType)
        {
            for (var current = classType; current != null; current = current.BaseClass)
            {
                yield return current;
            }

            foreach (var implemented in Type.ImplementedInterfaces(classType))
            {
                yield return implemented;
            }

            yield break;
        }

        if (target is InterfaceType interfaceType)
        {
            yield return interfaceType;

            foreach (var extended in Type.BaseInterfacesOf(interfaceType))
            {
                yield return extended;
            }

            yield break;
        }

        yield return target;
        if (Type.MethodLibraryOf(target) is { } library) yield return library;
    }

    private static Type WithoutNil(Type type)
    {
        if (type is not UnionType union)
        {
            return type;
        }

        var nonNil = union.Types.Where(member => member.Kind != TypeKind.PrimitiveNil).ToList();
        return nonNil.Count == 1 ? WithoutNil(nonNil[0]) : type;
    }
}
