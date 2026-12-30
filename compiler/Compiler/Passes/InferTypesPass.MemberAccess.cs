using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// The type of the member <paramref name="name"/> of a class where it is read, or assigned to.
    /// Reports the use of one that is not visible here, that cannot be read, or that only instances
    /// have while <paramref name="throughClass"/> names the class itself. <c>null</c> when the class
    /// has no such member.
    /// </summary>
    private Type? UseClassMember(PassContext pc, ClassType classType, string name, TextSpan span, bool throughClass, bool isAssigned)
    {
        var members = classType.MembersNamed(name).ToList();
        if (members.Count == 0) return null;

        var member = (throughClass ? members.Find(candidate => candidate.IsStatic) : null)
            ?? (isAssigned ? members.Find(candidate => candidate.Kind is MemberKind.Field or MemberKind.Setter) : null)
            ?? members.Find(candidate => candidate.Kind != MemberKind.Setter);
        if (member == null)
        {
            pc.Diag.Report(span, DiagnosticCode.ErrWriteOnlyProperty, name);
            return members[0].ValueType;
        }

        CheckMemberAccess(pc, member, span);
        if (throughClass && classType.IsCompiledFromSource && member is { IsStatic: false, Kind: not MemberKind.Method })
            pc.Diag.Report(span, DiagnosticCode.ErrInstanceMemberOfClass, name, member.Kind == MemberKind.Field ? "field" : "property", member.OwnerName);

        if (member.Kind == MemberKind.Method && ValueOfOverloads(pc, OverloadsOf(pc, classType, member).Select(Reached)) is { } overloaded) return GetType(pc, overloaded);
        if (member is { Kind: MemberKind.Method, IsStatic: true, Type: FunctionType function }) return Reached(function);

        return member is { Owner: InterfaceType, Kind: MemberKind.Method, IsStatic: false }
            ? WithReceiver(pc, classType, (FunctionType)member.Type)
            : member.ValueType;

        FunctionType Reached(FunctionType function) => throughClass && member.IsStatic ? ThroughClass(pc, classType, function) : function;
    }

    /// <summary>The signatures of the method <paramref name="member"/> an object of <paramref name="classType"/> has, one for each overload.</summary>
    private IEnumerable<FunctionType> OverloadsOf(PassContext pc, ClassType classType, ClassMember member) => member.Owner is InterfaceType
        ? CollectMethodOverloads(pc, classType, member.Name, member.IsStatic).Fns
        : OverloadSignature.VisibleOverloads(classType, member.Name, member.IsStatic).Select(overload => overload.Function);

    /// <summary>
    /// Reports the use of a private member outside the class declaring it, and of a protected one
    /// outside that class and those extending it.
    /// </summary>
    private void CheckMemberAccess(PassContext pc, ClassMember member, TextSpan span)
    {
        if (member.Owner is not ClassType owner) return;

        if (member.Visibility == MemberVisibility.Private && _currentClass?.Definition != owner.Definition)
            pc.Diag.Report(span, DiagnosticCode.ErrPrivateAccess, member.Name, owner.Name);
        else if (member.Visibility == MemberVisibility.Protected && (_currentClass == null || !DerivesFrom(_currentClass, owner)))
            pc.Diag.Report(span, DiagnosticCode.ErrProtectedAccess, member.Name, owner.Name);
    }

    /// <summary>The member <paramref name="name"/> of an interface or of one it extends.</summary>
    private static ClassMember? InterfaceMember(InterfaceType contract, string name) =>
        Type.BaseInterfacesOf(contract).Prepend(contract).SelectMany(current => current.OwnMembersNamed(name)).FirstOrDefault();

    /// <summary>
    /// The type of <c>value["name"]</c> on a class or interface that has a member of that name,
    /// which is the same as <c>value.name</c>. <c>null</c> for any other key.
    /// </summary>
    private TypID? MemberByKey(PassContext pc, IndexAccessExpr access, Type owner, bool isAssigned)
    {
        if (access.Index is not StringLiteralExpr key) return null;

        return owner is InterfaceType contract
            ? InterfaceMember(contract, key.Value)?.ValueType.ID
            : Type.ClassOf(owner) is { } classType ? UseClassMember(pc, classType, key.Value, access.Index.Span, owner is ClassTableType, isAssigned)?.ID : null;
    }

    /// <summary>Whether <paramref name="expression"/> is the name of a class, rather than a variable or field holding one.</summary>
    private static bool IsClassName(PassContext pc, Expr expression) => ClassReference.IsClass(pc.Pkg!, expression);

    /// <summary>
    /// Reports an assignment, or a <c>++</c> or <c>~~</c>, to a property that only has a getter, and warns about
    /// one to a static field written through an object, which the class does not see.
    /// </summary>
    private bool ReportsReadOnly(PassContext pc, Expr target)
    {
        if (target is DotAccessExpr { Extension: not null } extended)
        {
            pc.Diag.Report(extended.FieldName.Span, DiagnosticCode.ErrWriteToReadonly, extended.FieldName.Name);
            return true;
        }

        var (owner, name, span) = target switch
        {
            DotAccessExpr access => (access.Object, access.FieldName.Name, access.FieldName.Span),
            IndexAccessExpr { Index: StringLiteralExpr key } access => (access.Object, key.Value, key.Span),
            _ => default,
        };
        var type = owner == null ? null : GetType(pc, MemberTypeOf(pc, StripNil(pc, FirstValue(pc, owner.Type))));
        if (Type.ClassOf(type) is not { } classType) return false;

        var members = classType.MembersNamed(name).ToList();
        if (classType.IsCompiledFromSource && type is ClassType && members.Find(member => member is { IsStatic: true, Kind: MemberKind.Field }) is { } shared)
            pc.Diag.Report(span, DiagnosticCode.WarnStaticFieldOfInstance, name, shared.OwnerName);

        if (!members.Exists(member => member.Kind == MemberKind.Getter) || members.Exists(member => member.Kind is MemberKind.Field or MemberKind.Setter)) return false;

        pc.Diag.Report(span, DiagnosticCode.ErrWriteToReadonly, name);
        return true;
    }

    /// <summary>
    /// Reports a call with ':' to a function of a class or interface that takes no receiver. Lua
    /// would pass the receiver as the first argument and shift the others.
    /// </summary>
    private static bool ReportsNeedlessColon(PassContext pc, MethodCallExpr call, Type receiver)
    {
        var name = call.MethodName.Name;
        var member = receiver is InterfaceType interfaceType
            ? InterfaceMember(interfaceType, name)
            : Type.ClassOf(WithStaticMethod(receiver, name) ?? receiver)?.MembersNamed(name).FirstOrDefault(candidate => candidate.Kind == MemberKind.Method);
        if (member is not { Kind: MemberKind.Method, IsStatic: true, Type: FunctionType function } || StartsWithSelfParam(function)) return false;

        var contract = member.Owner as InterfaceType ?? ((ClassType)member.Owner).InheritedDefaults.Find(inherited => inherited.IsStatic && inherited.Name == name)?.Contract;
        pc.Diag.Report(call.MethodName.Span, DiagnosticCode.ErrFunctionCalledWithColon, name, contract?.Name ?? member.OwnerName,
            contract == null ? "static" : "function", call.Object is NameExpr named ? named.Name.Name : "obj");
        return true;
    }

    /// <summary>
    /// Resolves a member that neither a class nor anything it extends or implements has: an
    /// extension method, or a mistake, which is reported rather than let through as <c>any</c>.
    /// </summary>
    private TypID ResolveUndeclaredMember(PassContext pc, Type receiver, ClassType classType, DotAccessExpr dot)
    {
        var name = dot.FieldName.Name;
        if (FindExtension(pc, receiver, ExtensionMemberKind.Method, name) is { Signature: { } extension }) return extension.ID;
        if (name == "new" && ClassReference.MemberOfModule(pc.Pkg!, dot.Object as DotAccessExpr) != null) return ConstructorValue(pc, classType, dot);
        if (receiver is ClassTableType && ReportsExtensionOfInstances(pc, classType, dot.FieldName)) return pc.Types.PrimAny.ID;

        if (classType.Name.Length > 0 && !Type.HasUnknownParent(classType))
            pc.Diag.ReportWithHelp(dot.FieldName.Span, DiagnosticCode.ErrNoSuchField, ConstructorHelp(pc, dot.Object, name), null, classType.Name, name);
        return pc.Types.PrimAny.ID;
    }

    /// <summary>What to write instead of <c>Player.new(...)</c>, the way plain Lua creates an instance.</summary>
    private static string? ConstructorHelp(PassContext pc, Expr receiver, string member) =>
        member == "new" && receiver is NameExpr name && pc.Types.GetByID(receiver.Type, out var type) && type is ClassTableType ? $"create an instance with 'new {name.Name.Name}(...)'" : null;

    /// <summary>
    /// The method of an interface as an object of <paramref name="receiver"/> has it: with a leading
    /// <c>self</c> parameter, unless the declaration writes one itself.
    /// </summary>
    private FunctionType WithReceiver(PassContext pc, Type receiver, FunctionType method) =>
        StartsWithSelfParam(method) ? method : WithSelfParam(pc, receiver, method);

    /// <summary>The type of <c>value.name</c> for the method <paramref name="method"/> of an interface, which is no call.</summary>
    private TypID MethodValue(PassContext pc, InterfaceType receiver, ClassMember method)
    {
        var overloads = CollectMethodOverloads(pc, receiver, method.Name, staticOnly: false).Fns.Select(overload => WithReceiver(pc, receiver, overload));
        return ValueOfOverloads(pc, overloads) ?? WithReceiver(pc, receiver, (FunctionType)method.Type).ID;
    }
}
