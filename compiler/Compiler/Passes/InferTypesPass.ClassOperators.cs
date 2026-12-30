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
    /// evaluates them as <c>b &lt; a</c> and <c>b &lt;= a</c>. Runs before the string concatenation
    /// shortcut, since a class may accept a string operand.
    /// </summary>
    private bool TryClassBinaryOperator(PassContext pc, BinaryExpr binary, TypID left, TypID right, out TypID result)
    {
        result = pc.Types.PrimAny.ID;
        if (BinaryOpToMetamethod(binary.Op) is not { } metamethod) return false;

        var isSwapped = binary.Op is BinaryOp.Gt or BinaryOp.Gte;
        var (receiver, argument) = isSwapped ? (binary.Right, binary.Left) : (binary.Left, binary.Right);
        var (receiverType, argumentType) = isSwapped ? (right, left) : (left, right);
        var isEquality = binary.Op is BinaryOp.Eq or BinaryOp.Neq;
        if (isEquality && argumentType == pc.Types.PrimNil.ID) return false;

        if (OperatorsOf(pc, receiverType, metamethod) is { Overloads.Count: > 0 } declared)
        {
            var arguments = new CallArguments(binary.Span, [argument], [receiverType, argumentType], receivers: 1);
            if (PickOperator(pc, declared.Class, metamethod, arguments) is not { } picked)
            {
                var accepted = declared.Overloads.Where(overload => overload.ParamTypes.Count > 1)
                    .Select(overload => TypeName(pc, overload.ParamTypes[1].ID)).Distinct();
                pc.Diag.Report(argument.Span, DiagnosticCode.ErrTypeMismatch, string.Join(" or ", accepted), TypeName(pc, argumentType));
                return true;
            }

            binary.CallsOperatorDirectly = isEquality && MayBeNoTable(pc, argumentType) && picked.ParamTypes.Count > 1 && MayBeNoTable(pc, picked.ParamTypes[1].ID);
            result = isEquality || IsOrder(binary.Op) ? pc.Types.PrimBool.ID : SpecializedReturn(pc, picked, arguments);
            return true;
        }

        if (isEquality || JoinsText()) return false;
        if (OperatorsOf(pc, StripNil(pc, argumentType), metamethod) is not { Overloads: [.., var other] } owner || receiverType == pc.Types.PrimNever.ID)
        {
            if (!IsMissingOperator(pc, receiverType, argumentType, metamethod, out var classType)) return false;

            var expected = IsOrder(binary.Op) ? "number or string" : binary.Op == BinaryOp.Concat ? "string or number" : "number";
            var spelling = isSwapped ? $", which 'a {OperatorSymbol(metamethod).Replace('<', '>')} b' calls as 'b {OperatorSymbol(metamethod)} a'" : "";
            pc.Diag.ReportWithHelp(receiver.Span, DiagnosticCode.ErrTypeMismatch,
                $"'{classType.Name}' has no 'operator {OperatorSymbol(metamethod)}'{spelling}", null, expected, TypeName(pc, receiverType));
            result = IsOrder(binary.Op) ? pc.Types.PrimBool.ID : binary.Op == BinaryOp.Concat ? pc.Types.PrimString.ID : pc.Types.PrimNumber.ID;
            return true;
        }

        if (receiverType != pc.Types.PrimAny.ID)
        {
            var symbol = OperatorSymbol(metamethod);
            pc.Diag.ReportWithHelp(receiver.Span, DiagnosticCode.ErrTypeMismatch,
                $"'operator {symbol}' of '{owner.Class.Name}' needs an instance of it on its left side{(isSwapped ? $", and 'a {symbol.Replace('<', '>')} b' is 'b {symbol} a'" : "")}",
                null, TypeName(pc, owner.Class.ID), TypeName(pc, receiverType));
        }

        result = IsOrder(binary.Op) ? pc.Types.PrimBool.ID : other.ReturnType.ID;
        return true;

        bool JoinsText() => binary.Op == Codegen.LuaGenerator.ConcatOperator(pc.Config) && (IsText(pc, left) || IsText(pc, right));
    }

    /// <summary>
    /// Whether <paramref name="receiver"/> is an instance of a class without the operator
    /// <paramref name="metamethod"/>, and <paramref name="argument"/> brings none along either.
    /// </summary>
    private bool IsMissingOperator(PassContext pc, TypID receiver, TypID argument, string metamethod, out ClassType classType)
    {
        classType = OperatorsOf(pc, receiver, metamethod)?.Class!;
        return classType != null && TryGetMetamethodReturn(pc, receiver, metamethod) == null && TryGetMetamethodReturn(pc, argument, metamethod) == null;
    }

    private static bool IsOrder(BinaryOp op) => op is BinaryOp.Lt or BinaryOp.Lte or BinaryOp.Gt or BinaryOp.Gte;

    /// <summary>Types an operator with one operand that the class of the operand declares.</summary>
    private bool TryClassUnaryOperator(PassContext pc, UnaryExpr unary, TypID operand, out TypID result)
    {
        result = pc.Types.PrimAny.ID;
        if (UnaryOpToMetamethod(unary.Op) is not { } metamethod) return false;
        if (OperatorsOf(pc, operand, metamethod) is not { Overloads.Count: > 0 } declared) return false;

        var arguments = new CallArguments(unary.Span, [], [operand], receivers: 1);
        if (PickOperator(pc, declared.Class, metamethod, arguments) is not { } picked) return false;

        result = SpecializedReturn(pc, picked, arguments);
        return true;
    }

    /// <summary>
    /// The overloads of the operator <paramref name="metamethod"/> that a value of
    /// <paramref name="operand"/> has: those of its class, or of the class bounding a type parameter.
    /// </summary>
    private (ClassType Class, List<FunctionType> Overloads)? OperatorsOf(PassContext pc, TypID operand, string metamethod)
    {
        if (!pc.Pkg!.Types.GetByID(MemberTypeOf(pc, operand), out var type) || type is not ClassType classType) return null;

        return (classType, CollectMethodOverloads(pc, classType, metamethod, staticOnly: false).Fns);
    }

    /// <summary>
    /// The overload of the operator <paramref name="metamethod"/> that takes the operands. One of a
    /// side this file does not run on is only picked when no other fits, and reported.
    /// </summary>
    private FunctionType? PickOperator(PassContext pc, ClassType classType, string metamethod, CallArguments arguments)
    {
        var (overloads, sides) = CollectMethodOverloads(pc, classType, metamethod, staticOnly: false);
        if (PickOverload(pc, overloads, sides, arguments) is { } picked) return picked.Function;

        var fileMask = ResolveFileSideMask(pc);
        var index = sides.FindIndex(side => !side.IsAccessibleFrom(fileMask));
        if (index < 0 || PickOverload(pc, overloads, [], arguments) is not { } hidden) return null;

        pc.Diag.Report(arguments.Span, DiagnosticCode.ErrSymbolWrongSide, $"{classType.Name}.operator {OperatorSymbol(metamethod)}", sides[index].Format(), fileMask.Format());
        return hidden.Function;
    }

    /// <summary>
    /// Whether a value of <paramref name="type"/> may be something other than a table or
    /// <c>nil</c>. Lua only calls <c>__eq</c> for two tables.
    /// </summary>
    private bool MayBeNoTable(PassContext pc, TypID type)
    {
        return MembersOf(pc, WithoutLiterals(pc, type)).Any(member => member.Kind switch
        {
            TypeKind.PrimitiveNil or TypeKind.Class or TypeKind.Interface or TypeKind.Struct or TypeKind.TableArray or TypeKind.TableMap => false,
            _ => true,
        });
    }
}
