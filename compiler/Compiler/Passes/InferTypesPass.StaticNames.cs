using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>Static methods with several overloads that their class uses by the name alone, which means what <c>ClassName.name</c> does.</summary>
public sealed partial class InferTypesPass
{
    /// <summary>The class each static method is declared in, by the symbol its name has inside that class.</summary>
    private readonly Dictionary<SymID, ClassType> _classesOfStaticMethods = [];

    /// <summary>The class whose static method with several overloads <paramref name="name"/> is, or <c>null</c> when it is something else.</summary>
    private ClassType? ClassOfOverloads(NameRef name) =>
        _classesOfStaticMethods.TryGetValue(name.Sym, out var owner) && OverloadNames.IsSplit(owner, name.Name, isStatic: true) ? owner : null;

    /// <summary>Types a call of <paramref name="callee"/>, the static method of <paramref name="owner"/>, and notes the function of the overload it runs.</summary>
    private TypID CallStaticMethod(PassContext pc, NameExpr callee, ClassType owner, CallArguments arguments, bool isAwaited, out CheckedCall? called)
    {
        called = null;
        callee.OverloadName = null;
        var name = callee.Name.Name;
        var (overloads, sides) = CollectMethodOverloads(pc, owner, name, staticOnly: true);
        if (PickMethod(pc, owner, callee.Name, overloads, sides, arguments, isAwaited) is not { } picked)
        {
            ReportNoMatchingOverload(pc, name, overloads, arguments, skipSelf: false);
            return pc.Types.PrimAny.ID;
        }

        callee.OverloadName = FunctionNameOf(owner, name, picked, isStatic: true);
        if (callee.Name.Overloads?.ElementAtOrDefault(picked.Index) is { } symbol && symbol != SymID.Invalid) callee.Name.Sym = symbol;
        return CompleteCall(pc, picked, arguments, isAwaited, out called);
    }

    /// <summary>The type of <paramref name="read"/>, the static method of <paramref name="owner"/>, where it is no call: a value taking the arguments of any overload.</summary>
    private TypID ReadStaticMethod(PassContext pc, NameExpr read, ClassType owner)
    {
        var name = read.Name.Name;
        read.OverloadName = ReferenceEquals(read, _assignmentTarget) ? null : OverloadNames.PickerOf(owner, name, isStatic: true);
        return ValueOfOverloads(pc, OverloadSignature.VisibleOverloads(owner, name, isStatic: true).Select(overload => overload.Function)) ?? LookupSymbolType(pc, read.Name.Sym);
    }
}
