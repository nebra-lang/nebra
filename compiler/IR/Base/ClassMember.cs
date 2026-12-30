namespace Nebra.IR;

/// <summary>What a member of a class or interface is.</summary>
public enum MemberKind
{
    Field,
    Method,
    Getter,
    Setter,
}

/// <summary>From where a member can be used: everywhere, the class and those extending it, or the class alone.</summary>
public enum MemberVisibility
{
    Public,
    Protected,
    Private,
}

/// <summary>
/// One member of a class: what it is, who may use it, and the class or interface it comes from.
/// <see cref="Type"/> is the type of a field, the last signature of a method and the signature of
/// an accessor.
/// </summary>
public sealed record ClassMember(string Name, MemberKind Kind, bool IsStatic, bool IsAbstract, MemberVisibility Visibility, Type Owner, Type Type)
{
    /// <summary>The name of the class or interface declaring the member.</summary>
    public string OwnerName => Owner is InterfaceType contract ? contract.Name : ((ClassType)Owner).Name;

    /// <summary>What reading the member gives, or for a setter what it takes.</summary>
    public Type ValueType => Kind switch
    {
        MemberKind.Getter => ((FunctionType)Type).ReturnType,
        MemberKind.Setter when Type is FunctionType { ParamTypes: [.., var assigned] } => assigned,
        _ => Type,
    };

    /// <summary>
    /// Whether the member and <paramref name="other"/> are the same kind of thing, so that one of
    /// them may take the place of the other in a class extending the one that declares it.
    /// </summary>
    public bool IsSameKindAs(ClassMember other) =>
        IsStatic == other.IsStatic && (Kind == other.Kind || (IsAccessor && other.IsAccessor));

    private bool IsAccessor => Kind is MemberKind.Getter or MemberKind.Setter;

    /// <summary>The member in words, such as <c>static method</c>.</summary>
    public string Description => (IsStatic ? "static " : "") + Kind.ToString().ToLowerInvariant();
}

/// <summary>
/// Finds the members of classes, whichever way a class comes by them: declared by itself, by a
/// class it extends, or by an interface it implements.
/// </summary>
public static class ClassMembers
{
    /// <summary>
    /// Every member called <paramref name="name"/> that <paramref name="classType"/> has, the ones
    /// nearest to it first: its own, those of the classes it extends, those of its interfaces.
    /// </summary>
    public static IEnumerable<ClassMember> MembersNamed(this ClassType classType, string name)
    {
        return Type.ClassChainOf(classType).SelectMany(current => current.OwnMembersNamed(name))
            .Concat(Type.ImplementedInterfaces(classType).SelectMany(contract => contract.OwnMembersNamed(name)));
    }

    /// <summary>The members called <paramref name="name"/> that the classes <paramref name="classType"/> extends have.</summary>
    public static IEnumerable<ClassMember> InheritedMembersNamed(this ClassType classType, string name)
    {
        return classType.BaseClass == null ? [] : Type.ClassChainOf(classType.BaseClass).SelectMany(current => current.OwnMembersNamed(name));
    }

    /// <summary>
    /// The interfaces the class <paramref name="classType"/> itself fits, and not only an object of it: those it
    /// implements all members of, and there is one, with static ones.
    /// </summary>
    public static IEnumerable<InterfaceType> InterfacesOfItself(this ClassType classType) => Type.ImplementedInterfaces(classType).Where(contract =>
        Type.BaseInterfacesOf(contract).Prepend(contract).SelectMany(part => part.Fields.Keys.Concat(part.Methods.Keys)).ToList() is { Count: > 0 } members
        && members.TrueForAll(name => classType.MembersNamed(name).FirstOrDefault() is { IsStatic: true }));

    /// <summary>The members called <paramref name="name"/> that <paramref name="classType"/> declares itself.</summary>
    public static IEnumerable<ClassMember> OwnMembersNamed(this ClassType classType, string name)
    {
        if (classType.InstanceFields.TryGetValue(name, out var field)) yield return Member(MemberKind.Field, field.Type, classType.StaticFields.Contains(name));
        if (classType.Methods.TryGetValue(name, out var method)) yield return Member(MemberKind.Method, method);
        if (classType.Getters.TryGetValue(name, out var getter)) yield return Member(MemberKind.Getter, getter);
        if (classType.Setters.TryGetValue(name, out var setter)) yield return Member(MemberKind.Setter, setter);
        if (classType.StaticMethods.TryGetValue(name, out var function)) yield return Member(MemberKind.Method, function, isStatic: true);

        ClassMember Member(MemberKind kind, Type type, bool isStatic = false)
        {
            var visibility = classType.PrivateMembers.Contains(name) ? MemberVisibility.Private
                : classType.ProtectedMembers.Contains(name) ? MemberVisibility.Protected
                : MemberVisibility.Public;
            return new ClassMember(name, kind, isStatic, kind == MemberKind.Method && !isStatic && classType.AbstractMethods.Contains(name), visibility, classType, type);
        }
    }

    /// <summary>
    /// The members called <paramref name="name"/> that <paramref name="contract"/> declares itself. A
    /// member written with <c>function</c> has no receiver, so it counts as static.
    /// </summary>
    public static IEnumerable<ClassMember> OwnMembersNamed(this InterfaceType contract, string name)
    {
        if (contract.Fields.TryGetValue(name, out var field))
            yield return new ClassMember(name, MemberKind.Field, false, true, MemberVisibility.Public, contract, field.Type);
        if (contract.Methods.TryGetValue(name, out var method))
            yield return new ClassMember(name, MemberKind.Method, contract.IsFunctionMember(name), !contract.DefaultMethods.Contains(name), MemberVisibility.Public, contract, method);
    }
}
