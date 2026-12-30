using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// Types an operator on <paramref name="receiver"/>, a value of a union in which at least one class
    /// declares the operator <paramref name="metamethod"/>. Every other type but <c>nil</c> has to have
    /// it as well, by its class or, as <paramref name="builtin"/> tells, from Lua. The result is what
    /// any of them gives.
    /// </summary>
    private bool TryUnionOperator(PassContext pc, Expr receiver, TypID receiverType, string metamethod, CallArguments arguments,
        Func<Type, Type?> builtin, out TypID result)
    {
        result = pc.Types.PrimAny.ID;
        if (GetType(pc, receiverType) is not (UnionType or TypeParameterType)) return false;

        var members = OperandsOf(pc, receiverType);
        if (members.Count < 2 || !members.Exists(member => HasOperator(pc, member, metamethod))) return false;

        EnsureNotNil(pc, receiver.Span, receiverType);
        var results = new List<Type>();
        foreach (var member in members)
        {
            if (HasOperator(pc, member, metamethod))
            {
                var classType = (ClassType)member;
                var help = $"that is what 'operator {OperatorSymbol(metamethod)}' of '{classType.Name}' takes";
                if (ApplyOperator(pc, classType, metamethod, arguments.WithReceiver(member.ID), null, out _, help) is not { } given) return true;
                results.Add(GetType(pc, given));
            }
            else if (builtin(member) is { } given)
            {
                results.Add(given);
            }
            else
            {
                ReportMissingOperator(pc, receiver, receiverType, member, metamethod, "a type with the operator");
                return true;
            }
        }

        result = JoinTypes(pc, results);
        return true;
    }

    private void ReportMissingOperator(PassContext pc, Expr receiver, TypID receiverType, Type member, string metamethod, string expected) =>
        pc.Diag.ReportWithHelp(receiver.Span, DiagnosticCode.ErrTypeMismatch,
            $"'{TypeName(pc, member.ID)}' has no 'operator {OperatorSymbol(metamethod)}' that fits; find out which type the value has with 'is' first",
            null, expected, TypeName(pc, receiverType));

    private bool HasOperator(PassContext pc, Type type, string metamethod) =>
        type is ClassType classType && CollectMethodOverloads(pc, classType, metamethod, staticOnly: false).Fns.Count > 0;

    /// <summary>What Lua itself gives for a value of <paramref name="left"/> and one of <paramref name="right"/>, or <c>null</c> where it has no such operator for them.</summary>
    private Type? BuiltinResult(PassContext pc, BinaryOp op, Type left, TypID right)
    {
        if (left.Kind == TypeKind.PrimitiveAny || right == pc.Types.PrimAny.ID) return IsOrder(op) ? pc.Types.PrimBool : pc.Types.PrimAny;

        var kinds = OperandsOf(pc, right).Select(operand => operand.Kind).ToHashSet();
        if (op == BinaryOp.Concat) return IsJoined(left.Kind) && kinds.All(IsJoined) ? pc.Types.PrimString : null;
        if (IsOrder(op)) return IsJoined(left.Kind) && kinds.SetEquals([left.Kind]) ? pc.Types.PrimBool : null;
        return left.Kind == TypeKind.PrimitiveNumber && kinds.SetEquals([TypeKind.PrimitiveNumber]) ? pc.Types.PrimNumber : null;

        static bool IsJoined(TypeKind kind) => kind is TypeKind.PrimitiveNumber or TypeKind.PrimitiveString;
    }

    /// <summary>What Lua itself gives for an operator with <paramref name="operand"/> alone, or <c>null</c> where it has no such operator for it.</summary>
    private Type? BuiltinResult(PassContext pc, UnaryOp op, Type operand) => operand.Kind switch
    {
        TypeKind.PrimitiveAny => pc.Types.PrimAny,
        TypeKind.PrimitiveNumber when op != UnaryOp.Length => pc.Types.PrimNumber,
        TypeKind.PrimitiveString or TypeKind.TableArray or TypeKind.TableMap or TypeKind.Struct when op == UnaryOp.Length => pc.Types.PrimNumber,
        _ => null,
    };

    /// <summary>
    /// Types <c>==</c> and <c>~=</c> on a value whose class declares <c>operator ==</c>. Lua calls it
    /// for two tables, so where the operator takes another value it is called directly. <c>nil</c>
    /// never reaches it. Of a union, a class whose operator takes no such value may not be asked then.
    /// </summary>
    private bool TryClassEquality(PassContext pc, BinaryExpr comparison, TypID left, TypID right)
    {
        const string metamethod = "__eq";
        if (GetType(pc, left) is not (ClassType or UnionType or TypeParameterType)) return false;

        var operands = OperandsOf(pc, left);
        var owners = operands.Where(operand => HasOperator(pc, operand, metamethod)).Cast<ClassType>().ToList();
        var given = MembersOf(pc, right).Where(member => member.Kind != TypeKind.PrimitiveNil).ToList();
        if (owners.Count == 0 || given.Count == 0) return false;

        var picks = (from owner in owners from value in given let picked = Pick(owner, value) select (Owner: owner, Value: value, Picked: picked, Taken: picked?.Function)).ToList();
        comparison.OverloadName = operands.Count == 1 && comparison.Left.HeldType == TypID.Invalid ? EqualityNameOf(picks[0].Owner, picks.ConvertAll(pick => (pick.Value, pick.Picked))) : null;
        comparison.CallsOperatorDirectly = picks.Exists(pick =>
            pick.Taken is { ParamTypes: [_, var parameter, ..] } && MayBeNoTable(pc, parameter.ID) && MayBeNoTable(pc, pick.Value.ID));

        var isTaken = picks.Exists(pick => pick.Taken != null);
        var refused = picks.Where(pick => pick.Taken == null).Select(pick => pick.Owner).FirstOrDefault();
        if (operands.Count > 1)
        {
            if (!isTaken) return false;
            if (!comparison.CallsOperatorDirectly || refused == null) return true;

            comparison.CallsOperatorDirectly = false;
            ReportRefusedOperand(pc, refused, metamethod, comparison.Right, StripNil(pc, right),
                $"that is what 'operator ==' of '{refused.Name}' takes; find out which type the value has with 'is' first");
            return true;
        }

        var reachesOperator = picks.Exists(pick => pick.Taken == null && (comparison.CallsOperatorDirectly || !MayBeNoTable(pc, pick.Value.ID)));
        if (!isTaken || reachesOperator)
        {
            comparison.CallsOperatorDirectly = false;
            ReportRefusedOperand(pc, owners[0], metamethod, comparison.Right, StripNil(pc, right), null);
        }

        return true;

        PickedOverload? Pick(ClassType owner, Type value) => PickOperator(pc, owner, metamethod, Operands(owner, value));

        CallArguments Operands(ClassType owner, Type value) => new(comparison.Span, [comparison.Right], [owner.ID, value.ID], receivers: 1);

        string? EqualityNameOf(ClassType owner, List<(Type Value, PickedOverload? Picked)> compared)
        {
            var names = compared.Select(pick => pick.Picked is { } picked ? FunctionNameOf(owner, metamethod, picked, isStatic: false) : null).Distinct().ToList();
            var isDirect = compared.Exists(pick => pick.Picked is { } picked && OperatorNameOf(pc, owner, metamethod, picked, Operands(owner, pick.Value)) != null);
            return isDirect && names is [var name] ? name : null;
        }
    }

    /// <summary>Whether the <c>operator ==</c> of <paramref name="type"/> takes a value of <paramref name="value"/>, so that the two may be equal.</summary>
    private bool EqualsByOperator(PassContext pc, Type type, Type value) =>
        type is ClassType classType && CollectMethodOverloads(pc, classType, "__eq", staticOnly: false).Fns
            .Exists(overload => overload.ParamTypes is [_, var parameter, ..] && IsTypeAssignable(pc, parameter.ID, value.ID));

    /// <summary>
    /// Checks a pattern of <c>match</c> that is a value like <c>scrutinee == value</c>, and returns
    /// whether an <c>operator ==</c> decides about it.
    /// </summary>
    private bool TryComparePattern(PassContext pc, MatchPattern pattern, Expr scrutinee, Expr value)
    {
        var comparison = pattern.Comparison = new BinaryExpr(NodeID.Invalid, pattern.Span, BinaryOp.Eq, scrutinee, value);
        return TryClassEquality(pc, comparison, FirstValue(pc, scrutinee.Type), FirstValue(pc, value.Type));
    }

    /// <summary>
    /// Types <c>container[key]</c>, read or assigned as <paramref name="name"/> tells, where every type
    /// <paramref name="container"/> may have is a class with that operator. A union with a table next to
    /// such a class is reported where <c>index_base</c> shifts the keys of the table alone.
    /// </summary>
    private bool TryUnionIndexOperator(PassContext pc, IndexAccessExpr access, Type container, string name, CallArguments arguments, out TypID result)
    {
        result = pc.Types.PrimAny.ID;
        if (container is not UnionType union || !union.Types.Exists(member => HasOperator(pc, member, name))) return false;

        if (union.Types.Find(member => !HasOperator(pc, member, name)) is { } other)
        {
            if (pc.Config.Code.IndexBase == 1 || IsTypeAssignable(pc, pc.Types.PrimString.ID, arguments.Types[0])) return false;
            pc.Diag.ReportWithHelp(access.Object.Span, DiagnosticCode.ErrTypeNotIndexable,
                $"the key is shifted by 'index_base' for '{TypeName(pc, other.ID)}' but not for 'operator []'; find out which type the value has with 'is' first",
                null, TypeName(pc, container.ID));
            return true;
        }

        access.UsesIndexOperator = true;
        result = ApplyToEveryMember(pc, union, member => TryClassOperator(pc, member, name, arguments, null, out var given, out _) ? given : null)!.Value;
        return true;
    }

    /// <summary>
    /// Types calling a value of a union in which at least one class declares <c>operator ()</c>. Every
    /// other type has to be called as well, as a function is.
    /// </summary>
    private bool TryUnionCallOperator(PassContext pc, FunctionCallExpr call, Type callee, CallArguments arguments, out TypID result)
    {
        result = pc.Types.PrimAny.ID;
        if (callee is not UnionType union || !union.Types.Exists(member => HasOperator(pc, member, CallOperator) || HasOperator(pc, member, "__call"))) return false;

        result = ApplyToEveryMember(pc, union, Call) ?? result;
        return true;

        TypID? Call(Type member)
        {
            if (TryClassOperator(pc, member, CallOperator, arguments, null, out var given, out _) || TryClassOperator(pc, member, "__call", arguments, null, out given, out _)) return given;
            if (member is FunctionType { Overloads.Count: 0 } function) return CompleteCall(pc, function, arguments);
            if (member.Kind is TypeKind.PrimitiveAny or TypeKind.PrimitiveFunction) return pc.Types.PrimAny.ID;

            ReportMissingOperator(pc, call.Callee, union.ID, member, CallOperator, "function");
            return null;
        }
    }

    /// <summary>
    /// The type of what <paramref name="apply"/> gives for any member of <paramref name="union"/>. It
    /// stops at the first one something is reported for, as the others would only repeat it.
    /// </summary>
    private TypID? ApplyToEveryMember(PassContext pc, UnionType union, Func<Type, TypID?> apply)
    {
        var reported = pc.Diag.Count;
        var results = new List<Type>();
        foreach (var member in union.Types)
        {
            if (apply(member) is not { } given) return null;
            results.Add(GetType(pc, given));
            if (pc.Diag.Count > reported) break;
        }

        return JoinTypes(pc, results);
    }

    /// <summary>
    /// The type <paramref name="step"/> gives its target where a class declares the <c>operator +</c>
    /// or <c>operator -</c> that <c>++</c> and <c>~~</c> stand for; <c>null</c> for a number.
    /// </summary>
    private TypID? SteppedByOperator(PassContext pc, IncDecExpr step, TypID target)
    {
        var result = TypID.Invalid;
        var one = new NumberLiteralExpr(NodeID.Invalid, step.Target.Span, "1", NumberKind.Int);
        var calculation = new BinaryExpr(NodeID.Invalid, step.Span, step.IsIncrement ? BinaryOp.Add : BinaryOp.Sub, step.Target, one);
        var isStepped = OperandsOf(pc, target).Exists(member => member is ClassType)
                        && TryClassBinaryOperator(pc, calculation, target, pc.Types.PrimNumber.ID, out result);
        step.OverloadName = calculation.OverloadName;
        return isStepped ? result : null;
    }
}
