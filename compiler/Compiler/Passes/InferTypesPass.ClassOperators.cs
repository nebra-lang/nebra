using Nebra.Compiler.Annotations;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// Types a binary operator that a class of one of its operands declares. The operator belongs to
    /// its left operand, which for <c>a &gt; b</c> and <c>a &gt;= b</c> is <c>b</c>, as Lua
    /// evaluates them as <c>b &lt; a</c> and <c>b &lt;= a</c>. Beside a left operand of unknown type,
    /// which may bring an operator of its own, only the kind of a comparison is known. Runs before
    /// the string concatenation shortcut, since a class may accept a string operand.
    /// </summary>
    private bool TryClassBinaryOperator(PassContext pc, BinaryExpr binary, TypID left, TypID right, out TypID result)
    {
        result = pc.Types.PrimAny.ID;
        binary.OverloadName = null;
        if (BinaryOpToMetamethod(binary.Op) is not { } metamethod) return false;

        if (binary.Op is BinaryOp.Eq or BinaryOp.Neq)
        {
            result = pc.Types.PrimBool.ID;
            return TryClassEquality(pc, binary, left, right);
        }

        var isSwapped = binary.Op is BinaryOp.Gt or BinaryOp.Gte;
        var (receiver, argument) = isSwapped ? (binary.Right, binary.Left) : (binary.Left, binary.Right);
        var (receiverType, argumentType) = isSwapped ? (right, left) : (left, right);

        if (ReportsOperatorOfClass(pc, receiver, receiverType, metamethod)) return true;
        if (OperatorsOf(pc, receiverType, metamethod) is { Overloads.Count: > 0 } declared)
        {
            EnsureNotNil(pc, receiver.Span, receiverType);
            var arguments = new CallArguments(binary.Span, [argument], [StripNil(pc, receiverType), LiteralOr(pc, argument, argumentType)], receivers: 1);
            result = ApplyOperator(pc, declared.Class, metamethod, arguments, receiver, out var directly) ?? result;
            binary.OverloadName = directly;
            if (IsOrder(binary.Op)) result = pc.Types.PrimBool.ID;
            return true;
        }

        var operand = new CallArguments(binary.Span, [argument], [LiteralOr(pc, argument, argumentType)]);
        if (TryUnionOperator(pc, receiver, receiverType, metamethod, operand, member => BuiltinResult(pc, binary.Op, member, argumentType), out result)) return true;

        if (IsTextOperator(pc, binary, left, right)) return false;
        if (OperatorsOf(pc, argumentType, metamethod) is not { Overloads.Count: > 0 } owner || receiverType == pc.Types.PrimNever.ID)
        {
            if (!IsMissingOperator(pc, receiverType, argumentType, metamethod, out var classType)) return false;

            var expected = IsOrder(binary.Op) || binary.Op == BinaryOp.Concat ? NumberOrString : "number";
            var spelling = isSwapped ? $", which 'a {OperatorSymbol(metamethod).Replace('<', '>')} b' calls as 'b {OperatorSymbol(metamethod)} a'" : "";
            pc.Diag.ReportWithHelp(receiver.Span, DiagnosticCode.ErrTypeMismatch,
                $"'{classType.Name}' has no 'operator {OperatorSymbol(metamethod)}'{spelling}", null, expected, TypeName(pc, receiverType));
            result = IsOrder(binary.Op) ? pc.Types.PrimBool.ID : binary.Op == BinaryOp.Concat ? pc.Types.PrimString.ID : pc.Types.PrimNumber.ID;
            return true;
        }

        if (receiverType == pc.Types.PrimAny.ID)
        {
            result = IsOrder(binary.Op) ? pc.Types.PrimBool.ID : pc.Types.PrimAny.ID;
        }
        else
        {
            var symbol = OperatorSymbol(metamethod);
            pc.Diag.ReportWithHelp(receiver.Span, DiagnosticCode.ErrTypeMismatch,
                $"'operator {symbol}' of '{owner.Class.Name}' needs an instance of it on its left side{(isSwapped ? $", and 'a {symbol.Replace('<', '>')} b' is 'b {symbol} a'" : "")}",
                null, TypeName(pc, owner.Class.ID), TypeName(pc, receiverType));
            var results = owner.Overloads.Select(overload => overload.ReturnType.ID).Distinct().ToList();
            result = IsOrder(binary.Op) ? pc.Types.PrimBool.ID : results is [var only] ? only : pc.Types.PrimAny.ID;
        }

        return true;
    }

    /// <summary>The type of a literal written as an operand or argument, such as <c>"a"</c>, which a parameter may ask for, and <paramref name="type"/> for anything else.</summary>
    private static TypID LiteralOr(PassContext pc, Expr written, TypID type) =>
        LiteralValue.Of(written) is { } literal ? pc.Types.LiteralOf(literal).ID : type;

    /// <summary>
    /// Whether <paramref name="receiver"/> is an instance of a class without the operator
    /// <paramref name="metamethod"/>, and <paramref name="argument"/> brings none along either.
    /// </summary>
    private bool IsMissingOperator(PassContext pc, TypID receiver, TypID argument, string metamethod, out ClassType classType)
    {
        classType = OperatorsOf(pc, receiver, metamethod)?.Class!;
        return classType != null && MetamethodOf(pc, receiver, metamethod) == null && MetamethodOf(pc, argument, metamethod) == null;
    }

    private static bool IsComparison(BinaryOp op) => op is BinaryOp.Eq or BinaryOp.Neq || IsOrder(op);

    private static bool IsOrder(BinaryOp op) => op is BinaryOp.Lt or BinaryOp.Lte or BinaryOp.Gt or BinaryOp.Gte;

    /// <summary>Types an operator with one operand that the class of the operand declares.</summary>
    private bool TryClassUnaryOperator(PassContext pc, UnaryExpr unary, TypID operand, out TypID result)
    {
        result = pc.Types.PrimAny.ID;
        if (UnaryOpToMetamethod(unary.Op) is not { } metamethod) return false;
        if (ReportsOperatorOfClass(pc, unary.Operand, operand, metamethod)) return true;
        if (TryUnionOperator(pc, unary.Operand, operand, metamethod, new CallArguments(unary.Span, [], []), member => BuiltinResult(pc, unary.Op, member), out result)) return true;
        if (OperatorsOf(pc, operand, metamethod) is not { Overloads.Count: > 0 } declared) return false;

        EnsureNotNil(pc, unary.Operand.Span, operand);
        var arguments = new CallArguments(unary.Span, [], [StripNil(pc, operand)], receivers: 1);
        if (PickOperator(pc, declared.Class, metamethod, arguments) is not { } picked) return false;

        result = SpecializedReturn(pc, picked.Function, arguments);
        return true;
    }

    /// <summary>
    /// The overloads of the operator <paramref name="metamethod"/> that a value of
    /// <paramref name="operand"/> has unless it is <c>nil</c>: those of its class, or of the class
    /// bounding a type parameter. <c>null</c> for any other type, also for a union of classes.
    /// </summary>
    private (ClassType Class, List<FunctionType> Overloads)? OperatorsOf(PassContext pc, TypID operand, string metamethod)
    {
        if (OperandsOf(pc, operand) is not [ClassType classType]) return null;

        return (classType, CollectMethodOverloads(pc, classType, metamethod, staticOnly: false).Fns);
    }

    /// <summary>
    /// The type the operator <paramref name="metamethod"/> of <paramref name="classType"/> gives for
    /// <paramref name="arguments"/>, the instance first, or <c>null</c> once the other operand is
    /// reported as one it does not take, with <paramref name="help"/>. It is called <paramref name="directly"/> as the function
    /// of that name where the one Lua calls might run another overload; of a union, given by no <paramref name="receiver"/>, it never is.
    /// </summary>
    private TypID? ApplyOperator(PassContext pc, ClassType classType, string metamethod, CallArguments arguments, Expr? receiver, out string? directly, string? help = null)
    {
        directly = null;
        if (PickOperator(pc, classType, metamethod, arguments) is { } picked) return SpecializedReturn(pc, ReachedAs(pc, classType, metamethod, picked, arguments, receiver, out directly).Function, arguments);

        ReportRefusedOperand(pc, classType, metamethod, arguments.Written[0], arguments.Types[1], help);
        return null;
    }

    /// <summary>
    /// What the operator <paramref name="metamethod"/> of <paramref name="classType"/> gives where <paramref name="picked"/> fits the operands,
    /// and the function it has to be called as <paramref name="directly"/>, as for <see cref="ApplyOperator"/>.
    /// </summary>
    private PickedOverload ReachedAs(PassContext pc, ClassType classType, string metamethod, PickedOverload picked, CallArguments arguments, Expr? receiver, out string? directly)
    {
        directly = receiver is { HeldType: var held } && held == TypID.Invalid ? OperatorNameOf(pc, classType, metamethod, picked, arguments) : null;
        return directly == null ? ThroughPlainName(pc, classType, metamethod, picked, arguments, isStatic: false) : picked;
    }

    private void ReportRefusedOperand(PassContext pc, ClassType classType, string metamethod, Expr operand, TypID type, string? help)
    {
        var accepted = CollectMethodOverloads(pc, classType, metamethod, staticOnly: false).Fns
            .Where(overload => overload.ParamTypes.Count > 1)
            .Select(overload => TypeName(pc, overload.ParamTypes[1].ID))
            .Distinct();
        pc.Diag.ReportWithHelp(operand.Span, DiagnosticCode.ErrTypeMismatch, help ?? NamedTypeHelp(pc, operand, classType.ID, GetType(pc, type)), null, string.Join(" or ", accepted), TypeName(pc, type));
    }

    /// <summary>
    /// The overload of the operator <paramref name="metamethod"/> that takes the operands. One of a
    /// side this file does not run on is only picked when no other fits, and reported.
    /// </summary>
    private PickedOverload? PickOperator(PassContext pc, ClassType classType, string metamethod, CallArguments arguments)
    {
        var (overloads, sides) = CollectMethodOverloads(pc, classType, metamethod, staticOnly: false);
        if (PickOverload(pc, overloads, sides, arguments) is { } picked) return picked;

        if (sides.TrueForAll(side => IsReachable(pc, side)) || PickOverload(pc, overloads, [], arguments) is not { } hidden) return null;

        pc.Diag.Report(arguments.Span, DiagnosticCode.ErrSymbolWrongSide, $"{classType.Name}.operator {OperatorSymbol(metamethod)}", sides[hidden.Index].Format(), ResolveFileSideMask(pc).Format());
        return hidden;
    }

    /// <summary>
    /// Whether a value of <paramref name="type"/> may be something other than a table or
    /// <c>nil</c>. Lua only calls <c>__eq</c> for two tables.
    /// </summary>
    private bool MayBeNoTable(PassContext pc, TypID type)
    {
        return MembersOf(pc, WithoutLiterals(pc, type)).Any(member => member.Kind switch
        {
            TypeKind.PrimitiveNil or TypeKind.Class or TypeKind.ClassTable or TypeKind.Interface or TypeKind.Struct or TypeKind.TableArray or TypeKind.TableMap => false,
            _ => true,
        });
    }
}
