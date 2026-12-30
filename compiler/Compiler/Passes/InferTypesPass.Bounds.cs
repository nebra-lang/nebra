using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>The open type parameters whose bounds are being checked, each with the type it stands for.</summary>
    private readonly HashSet<(TypID Parameter, TypID Argument)> _checkedBounds = [];

    /// <summary>
    /// Whether <paramref name="argument"/> can stand for an open type parameter. A bound may name the
    /// parameter itself: with <c>T extends Comparable&lt;T&gt;</c>, a <c>Version</c> has to be a
    /// <c>Comparable&lt;Version&gt;</c>. Bounds that name each other can ask the same question again
    /// while it is being answered. It adds nothing then.
    /// </summary>
    private bool FitsBounds(PassContext pc, TypeParameterType typeParameter, TypID argument)
    {
        if (!_checkedBounds.Add((typeParameter.ID, argument))) return true;

        try
        {
            if (typeParameter.ExtendsBound is { } extendsBound && !FitsBound(extendsBound)) return false;
            return typeParameter.ImplementsBounds.All(FitsBound);
        }
        finally
        {
            _checkedBounds.Remove((typeParameter.ID, argument));
        }

        bool FitsBound(TypID bound)
        {
            var type = GetType(pc, bound);
            if (!ContainsTypeParameter(type)) return IsTypeAssignable(pc, bound, argument);

            var expected = pc.Types.Substitute(type, new Dictionary<TypID, Type> { [typeParameter.ID] = GetType(pc, argument) });
            return IsTypeAssignable(pc, expected.ID, argument);
        }
    }
}
