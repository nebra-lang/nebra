using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>Functions held by a field or getter and called with <c>:</c>, as <c>button:onClick(event)</c>.</summary>
public sealed partial class InferTypesPass
{
    /// <summary>
    /// Types calling <paramref name="function"/>, which a value of type <paramref name="receiver"/> holds under
    /// <paramref name="name"/>, with <c>:</c>. Lua passes the receiver in front of <paramref name="arguments"/> like to
    /// a method, so a function that has no parameter for it is reported, and the arguments are checked as with <c>.</c>.
    /// </summary>
    private TypID CallHeldFunction(PassContext pc, NameRef name, FunctionType function, TypID receiver, CallArguments arguments, bool isAwaited, out CheckedCall? called)
    {
        called = null;
        IReadOnlyList<FunctionType> overloads = function.Overloads.Count > 0 ? function.Overloads : [function];
        var takesReceiver = overloads.Any(overload => TakesReceiver(pc, overload, receiver, arguments, isAwaited));
        if (!takesReceiver) pc.Diag.Report(name.Span, DiagnosticCode.WarnColonCallWithoutSelf, name.Name);

        var passed = takesReceiver ? arguments.WithReceiver(receiver) : arguments;
        if (overloads.Count == 1) return CompleteCall(pc, function, passed, isAwaited, out called);
        if (PickOverload(pc, overloads, [], passed, isAwaited) is { } picked) return CompleteCall(pc, ThroughDispatcher(pc, picked, overloads, passed), passed, isAwaited, out called);

        ReportNoMatchingOverload(pc, name.Name, overloads, passed, skipSelf: takesReceiver);
        return pc.Types.PrimAny.ID;
    }

    /// <summary>
    /// Reports <c>super:name(...)</c> for a field or getter, which <c>super</c> does not reach: a field belongs to the
    /// object and not to the class it extends, and a getter is no function of that class under its name.
    /// </summary>
    private bool ReportsHeldBySuper(PassContext pc, Type baseClass, NameRef name)
    {
        if (baseClass is not ClassType { IsCompiledFromSource: true } classType) return false;
        if (classType.MembersNamed(name.Name).FirstOrDefault(member => member.Kind != MemberKind.Setter) is not { IsStatic: false } held) return false;

        pc.Diag.ReportWithHelp(name.Span, DiagnosticCode.ErrNoSuchMethod, $"'{name.Name}' is a {held.Description}; call the function it holds with 'self.{name.Name}(...)'", null,
            TypeName(pc, classType.ID), name.Name);
        return true;
    }

    /// <summary>
    /// Whether the first parameter of <paramref name="function"/> is there for the receiver: it is called <c>self</c>, or
    /// takes a value of type <paramref name="receiver"/> while the arguments written do not fill the parameters alone.
    /// </summary>
    private bool TakesReceiver(PassContext pc, FunctionType function, TypID receiver, CallArguments arguments, bool isAwaited)
    {
        if (StartsWithSelfParam(function)) return true;
        if (function.ParamTypes.Count == 0 || !IsTypeAssignable(pc, Opened(pc, function).ParamTypes[0].ID, receiver)) return false;

        var called = AsCalled(pc, function, arguments, isAwaited);
        return called.ParamTypes.Count > arguments.Types.Count || !Takes(pc, called, arguments);
    }
}
