using Nebra.IR;
using NebraType = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>The type a value written at the cursor is expected to have.</summary>
public static class ExpectedTypeAtCursor
{
    /// <summary>
    /// The type expected at the placeholder of <paramref name="result"/>, as the compiler found it
    /// while it typed what is around it; null where none is expected. In a call no overload takes as
    /// far as it is written, it is the type of the parameter of the one that fits best.
    /// </summary>
    public static NebraType? Find(AnalysisResult result)
    {
        if (result.Placeholder is not { Owner: NameExpr value } placeholder) return null;
        if (TypeOf(result, value.ExpectedType) is { } expected) return expected;
        if (CallSignatures.CallAround(result, placeholder) is not { } call) return null;

        var index = CallSignatures.ArgumentsOf(call).ToList().FindIndex(argument => ReferenceEquals(argument, value));
        var signatures = CallSignatures.Of(result, call);
        return index >= 0 && signatures.Count > 0 ? signatures[CallSignatures.Fitting(result, signatures, CallSignatures.ArgumentsOf(call), index)].ArgumentType(index) : null;
    }

    /// <summary>
    /// Whether <paramref name="candidate"/>, the type of a value or the return type of a function,
    /// fits where <paramref name="expected"/> is wanted. Ranks completions only, so it follows the
    /// compiler's rules for the common cases and errs towards not fitting.
    /// </summary>
    public static bool Fits(NebraType candidate, NebraType expected)
    {
        if (candidate.ID == expected.ID) return true;
        if (expected.Kind == TypeKind.PrimitiveAny) return true;

        if (expected is UnionType expectedUnion) return expectedUnion.Types.Any(member => Fits(candidate, member));
        if (candidate is UnionType candidateUnion)
            return candidateUnion.Types.Where(member => member.Kind != TypeKind.PrimitiveNil).All(member => Fits(member, expected));
        if (candidate is LiteralType literal) return Fits(literal.BaseType, expected);

        return (candidate, expected) switch
        {
            (ClassType candidateClass, ClassType expectedClass) => ClassChain(candidateClass).Any(current => current.Definition == expectedClass.Definition),
            (ClassType candidateClass, InterfaceType expectedInterface) =>
                NebraType.ImplementedInterfaces(candidateClass).Any(iface => iface.Definition == expectedInterface.Definition),
            (InterfaceType candidateInterface, InterfaceType expectedInterface) =>
                NebraType.BaseInterfacesOf(candidateInterface).Prepend(candidateInterface).Any(iface => iface.Definition == expectedInterface.Definition),
            (EnumType candidateEnum, _) => expected.ID == candidateEnum.BaseType.ID,
            _ => false,
        };
    }

    private static IEnumerable<ClassType> ClassChain(ClassType classType)
    {
        for (var current = classType; current != null; current = current.BaseClass)
        {
            yield return current;
        }
    }

    private static NebraType? TypeOf(AnalysisResult result, TypID type)
    {
        if (type == TypID.Invalid || !result.Types.GetByID(type, out var resolved)) return null;
        return resolved.Kind == TypeKind.PrimitiveAny ? null : resolved;
    }
}
