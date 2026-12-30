using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>Calls of functions and methods whose overloads exist on different sides.</summary>
public sealed partial class InferTypesPass
{
    /// <summary>
    /// Picks the overload of <paramref name="member"/> of <paramref name="owner"/> that takes the arguments. One of a
    /// side this file does not run on is only picked when no other fits, and reported.
    /// </summary>
    private PickedOverload? PickMethod(PassContext pc, Type owner, NameRef member, IReadOnlyList<FunctionType> overloads,
        IReadOnlyList<Side> sides, CallArguments arguments, bool isAwaited) =>
        PickOnSide(pc, () => CheckMemberSidesPass.LabelOf(pc, owner, member.Name), member.Span, overloads, sides, arguments, isAwaited);

    /// <summary>
    /// Picks as <see cref="PickMethod"/> does and calls the function <paramref name="label"/> in a message. Where the
    /// file reaches no overload at all, <see cref="CheckSidesPass"/> and <see cref="CheckMemberSidesPass"/> report the
    /// name itself.
    /// </summary>
    private PickedOverload? PickOnSide(PassContext pc, Func<string> label, TextSpan span, IReadOnlyList<FunctionType> overloads,
        IReadOnlyList<Side> sides, CallArguments arguments, bool isAwaited)
    {
        if (PickOverload(pc, overloads, sides, arguments, isAwaited) is { } picked) return picked;
        if (sides.All(side => IsReachable(pc, side))) return null;
        if (PickOverload(pc, overloads, [], arguments, isAwaited) is not { } hidden) return null;

        if (sides.Any(side => IsReachable(pc, side)))
            pc.Diag.Report(span, DiagnosticCode.ErrSymbolWrongSide, label(), sides[hidden.Index].Format(), ResolveFileSideMask(pc).Format());
        return hidden;
    }

    /// <summary>
    /// Picks the overload of the value <paramref name="callee"/> gives that takes the arguments. Only a function read
    /// from a module imported as a whole still tells on which side each of its overloads exists.
    /// </summary>
    private PickedOverload? PickHeld(PassContext pc, Expr callee, FunctionType overloaded, CallArguments arguments, bool isAwaited)
    {
        if (callee is not DotAccessExpr member || ClassReference.OverloadsOfExport(pc.Pkg!, member) is not { Count: > 1 } symbols)
            return PickOverload(pc, overloaded.Overloads, [], arguments, isAwaited);

        var sides = overloaded.Overloads
            .Select(overload => symbols.Where(symbol => symbol.Type == overload.ID).Aggregate(Side.None, (side, symbol) => side | symbol.Side))
            .ToList();
        return PickOnSide(pc, () => member.FieldName.Name, member.FieldName.Span, overloaded.Overloads, sides, arguments, isAwaited);
    }
}
