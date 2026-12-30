using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>A class itself as a value, which has the static members of the class but is no instance of it.</summary>
public sealed partial class InferTypesPass
{
    /// <summary>
    /// Whether the class <paramref name="given"/> itself may be used where an <paramref name="expected"/> is: in
    /// place of a class it extends, and of an interface or a table type it has the members of as static ones.
    /// </summary>
    private bool ClassItselfFits(PassContext pc, Type expected, ClassTableType given) => expected switch
    {
        ClassTableType table => DerivesFrom(given.Class, table.Class),
        InterfaceType contract => given.Class.InterfacesOfItself()
            .Any(candidate => candidate.Definition == contract.Definition && TypeArgumentsFit(pc, InterfaceArguments(contract), InterfaceArguments(candidate))),
        StructType shape => HasEveryField(pc, given, shape),
        _ => false,
    };

    /// <summary>The type of the static member <paramref name="name"/> of <paramref name="classType"/>, <c>null</c> when it has none.</summary>
    private Type? StaticMemberOf(PassContext pc, ClassType classType, string name) => classType.MembersNamed(name).Any(member => member.IsStatic)
        ? UseClassMember(WithoutDiagnostics(pc), classType, name, TextSpan.Empty, throughClass: true, isAssigned: false)
        : null;

    /// <summary>The class <paramref name="value"/> is itself, unless it is <c>nil</c>; <c>null</c> for any other value.</summary>
    private ClassType? ClassItself(PassContext pc, Expr value) => (GetType(pc, StripNil(pc, FirstValue(pc, value.Type))) as ClassTableType)?.Class;

    /// <summary>Whether the place <paramref name="expression"/> reads, which is not typed yet, holds a class itself.</summary>
    private bool HoldsClass(PassContext pc, Expr expression) =>
        GetAccessPath(expression) is { } path && GetType(pc, StripNil(pc, ResolveAccessPathType(pc, path))) is ClassTableType;

    /// <summary>
    /// Reports the operator <paramref name="metamethod"/> of a class applied to the class <paramref name="operand"/>
    /// itself: the operators belong to its instances.
    /// </summary>
    private bool ReportsOperatorOfClass(PassContext pc, Expr operand, TypID type, string metamethod)
    {
        if (GetType(pc, StripNil(pc, type)) is not ClassTableType { Class: var classType } || !HasOperator(pc, classType, metamethod)) return false;

        ReportMismatch(pc, operand, classType.ID, type);
        return true;
    }

    /// <summary>Reports that the class <paramref name="classType"/> itself has no method <paramref name="call"/> could run.</summary>
    private void ReportNoMethodOfClass(PassContext pc, ClassType classType, MethodCallExpr call)
    {
        var name = call.MethodName.Name;
        if (ReportsExtensionOfInstances(pc, classType, call.MethodName)) return;

        var help = ConstructorHelp(pc, call.Object, name) ?? $"check the method name for a typo, or declare it in '{classType.Name}' as 'static function {name}()'";
        pc.Diag.ReportWithHelp(call.MethodName.Span, DiagnosticCode.ErrNoSuchMethod, help, null, TypeName(pc, classType.ID), name);
    }

    /// <summary>
    /// Reports the use of <paramref name="name"/> on the class <paramref name="classType"/> itself when an
    /// <c>extend</c> block adds a member of that name, which only the instances have.
    /// </summary>
    private bool ReportsExtensionOfInstances(PassContext pc, ClassType classType, NameRef name)
    {
        var isMethod = FindExtension(pc, classType, ExtensionMemberKind.Method, name.Name) != null;
        if (!isMethod && FindExtension(pc, classType, ExtensionMemberKind.Getter, name.Name) == null) return false;

        pc.Diag.Report(name.Span, DiagnosticCode.ErrInstanceMemberOfClass, name.Name, isMethod ? "method" : "property", classType.Name);
        return true;
    }

    /// <summary>The class with a static method <paramref name="name"/> among those a value of the union <paramref name="receiver"/> may be itself.</summary>
    private static Type? WithStaticMethod(Type receiver, string name) => receiver is UnionType union
        ? union.Types.Find(member => member is ClassTableType { Class: var classType } && classType.MembersNamed(name).FirstOrDefault() is { Kind: MemberKind.Method, IsStatic: true })
        : null;
}
