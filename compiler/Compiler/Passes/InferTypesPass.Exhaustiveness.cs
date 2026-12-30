using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>One value, or one type of values, a match has to handle.</summary>
    private sealed record MatchCase(Type Type, EnumType.Member? Member = null)
    {
        /// <summary>Whether the case stands for more values than can be listed, such as every number.</summary>
        public bool IsOpen => Member == null && Type is not LiteralType && Type.Kind != TypeKind.PrimitiveNil;
    }

    /// <summary>
    /// What a branch of a match tests for: a type, or a single value, which has no
    /// <paramref name="Value"/> when it is only known at runtime.
    /// </summary>
    private sealed record MatchTest(TypID Type, bool IsType, MatchCase? Value = null);

    private void CheckExhaustiveMatch(PassContext pc, MatchStmt match)
    {
        var hasDefault = match.Arms.Any(arm => arm is { Guard: null, Pattern.Kind: MatchPatternKind.Wildcard });
        var tests = match.Arms.Where(arm => arm.Guard == null).Select(arm => TestOf(pc, arm.Pattern)).OfType<MatchTest>().ToList();
        if (CheckEveryCase(pc, FirstValue(pc, match.Scrutinee.Type), tests, match.Span, hasDefault, yieldsValue: false)) _handlingEveryCase.Add(match);
        else _handlingEveryCase.Remove(match);
    }

    /// <summary>Checks a <c>match</c> that yields a value, and returns whether it has one for everything it may be given.</summary>
    private bool CheckExhaustiveMatch(PassContext pc, MatchExpr match)
    {
        var hasDefault = match.Arms.Any(arm => arm is { Guard: null, Pattern.Kind: MatchPatternKind.Wildcard });
        var tests = match.Arms.Where(arm => arm.Guard == null).Select(arm => TestOf(pc, arm.Pattern)).OfType<MatchTest>().ToList();
        return CheckEveryCase(pc, FirstValue(pc, match.Scrutinee.Type), tests, match.Span, hasDefault, yieldsValue: true);
    }

    /// <summary>
    /// Checks a chain of <c>if</c> and <c>elseif</c> like a match when each of its conditions
    /// tests the same place, with <c>is</c> or by comparing it with a literal, <c>nil</c> or an
    /// enum member. A lone <c>if</c> asks one question and is no match.
    /// </summary>
    private void CheckExhaustiveMatch(PassContext pc, IfStmt chain)
    {
        if (chain.ElseIfs.Count == 0) return;

        var tests = new List<MatchTest>();
        AccessPath? place = null;
        var placeType = TypID.Invalid;
        foreach (var condition in chain.ElseIfs.Select(clause => clause.Condition).Prepend(chain.Condition))
        {
            if (TestOf(pc, condition) is not { } tested || GetAccessPath(tested.Place) is not { } path) return;
            if (place != null && !place.Equals(path)) return;

            if (place == null) (place, placeType) = (path, tested.Place.Type);
            tests.Add(tested.Test);
        }

        if (CheckEveryCase(pc, placeType, tests, chain.Span, chain.ElseBody != null, yieldsValue: false)) _handlingEveryCase.Add(chain);
        else _handlingEveryCase.Remove(chain);
    }

    /// <summary>
    /// Reports a pattern no value of <paramref name="scrutinee"/> matches. One of its types has to be
    /// able to hold a value of <paramref name="pattern"/>, or the other way around.
    /// </summary>
    private void CheckPatternFits(PassContext pc, TypID scrutinee, TypID pattern, TextSpan span)
    {
        if (scrutinee == TypID.Invalid || pattern == TypID.Invalid) return;

        var patterns = MembersOf(pc, pattern).ToList();
        var fits = MembersOf(pc, scrutinee).Select(member => Evaluate(pc, member))
            .Any(member => patterns.Any(part => CanBecome(pc, member, part) || IsTypeAssignable(pc, part.ID, member.ID)));
        if (!fits) pc.Diag.Report(span, DiagnosticCode.ErrTypeMismatch, TypeName(pc, scrutinee), TypeName(pc, pattern));
    }

    /// <summary>
    /// Reports the cases of <paramref name="scrutinee"/> no test handles, as far as the
    /// <see cref="RulesSection.ExhaustiveMatch"/> rule asks for them, and returns whether every
    /// value has a branch. Of an open type such as <c>number</c> single values may be tested
    /// without the rest: the statement does nothing for it then, and where the match has to
    /// yield a value the default branch stands for the rest.
    /// </summary>
    private bool CheckEveryCase(PassContext pc, TypID scrutinee, List<MatchTest> tests, TextSpan span, bool hasDefault, bool yieldsValue)
    {
        if (!pc.Pkg!.Types.GetByID(scrutinee, out var type)) return hasDefault;

        var cases = CasesOf(pc, type).ToList();
        var missing = cases.Where(candidate => !tests.Any(test => Handles(pc, test, candidate))).ToList();
        var level = pc.Config.Rules.ExhaustiveMatch;
        if (level == ExhaustiveMatchLevel.None || (level == ExhaustiveMatchLevel.Relaxed && hasDefault)) return hasDefault || missing.Count == 0;

        var required = missing.Where(candidate => (yieldsValue && !hasDefault) || !IsPartlyTested(candidate)).ToList();
        if (required.Count > 0)
            pc.Diag.Report(span, DiagnosticCode.ErrNonExhaustiveMatch, FormatTypeName(type), string.Join(", ", required.Select(NameOf)));
        return hasDefault || missing.Count == 0;

        bool IsPartlyTested(MatchCase candidate) =>
            candidate.IsOpen && (cases.Count == 1 || tests.Any(test => !test.IsType && IsTypeAssignable(pc, candidate.Type.ID, test.Type)));
    }

    private static string NameOf(MatchCase candidate) => candidate switch
    {
        { Type: EnumType enumType, Member: { } member } => $"{enumType.Name}.{member.Name}",
        { Type.Kind: TypeKind.PrimitiveAny } => "every other value",
        _ => FormatTypeName(candidate.Type),
    };

    private IEnumerable<MatchCase> CasesOf(PassContext pc, Type type) => Evaluate(pc, type) switch
    {
        UnionType union => union.Types.SelectMany(member => CasesOf(pc, member)),
        EnumType { Members.Count: > 0 } enumType => enumType.Members.Select(member => new MatchCase(enumType, member)),
        { Kind: TypeKind.PrimitiveBool } => [new MatchCase(pc.Types.LiteralOf(LiteralValue.Of(true))), new MatchCase(pc.Types.LiteralOf(LiteralValue.Of(false)))],
        var single => [new MatchCase(single)],
    };

    private bool Handles(PassContext pc, MatchTest test, MatchCase candidate)
    {
        if (!test.IsType) return test.Value == candidate;
        if (test.Type == pc.Types.PrimAny.ID || test.Type == candidate.Type.ID) return true;
        if (candidate.Type.Kind == TypeKind.PrimitiveNil) return IsNullable(pc, test.Type);
        return candidate.Type.Kind != TypeKind.PrimitiveAny && IsTypeAssignable(pc, test.Type, candidate.Type.ID);
    }

    private MatchTest? TestOf(PassContext pc, MatchPattern pattern) => pattern switch
    {
        { Kind: MatchPatternKind.TypeBinding, TypeRef.ResolvedType: var type } when type != TypID.Invalid => new MatchTest(type, true),
        { Kind: MatchPatternKind.Value, ValueExpr: { } value } => new MatchTest(value.Type, false, ConstantOf(pc, value)),
        _ => null,
    };

    /// <summary>The place a condition tests and what it tests for, or <c>null</c> where it asks something else.</summary>
    private (Expr Place, MatchTest Test)? TestOf(PassContext pc, Expr condition)
    {
        switch (Unparen(condition))
        {
            case TypeCheckExpr { TargetType.ResolvedType: var type } check when type != TypID.Invalid:
                return (check.Inner, new MatchTest(type, true));
            case BinaryExpr { Op: BinaryOp.Eq } comparison when ConstantOf(pc, comparison.Right) is { } value:
                return (comparison.Left, new MatchTest(comparison.Right.Type, false, value));
            case BinaryExpr { Op: BinaryOp.Eq } comparison when ConstantOf(pc, comparison.Left) is { } value:
                return (comparison.Right, new MatchTest(comparison.Left.Type, false, value));
            default:
                return null;
        }
    }

    /// <summary>The case a literal, <c>nil</c> or an enum member stands for, or <c>null</c> for any other expression.</summary>
    private MatchCase? ConstantOf(PassContext pc, Expr expression)
    {
        var value = Unparen(expression);
        if (value is NilLiteralExpr) return new MatchCase(pc.Types.PrimNil);
        if (LiteralValue.Of(value) is { } literal) return new MatchCase(pc.Types.LiteralOf(literal));

        var name = value switch
        {
            DotAccessExpr member => member.FieldName.Name,
            NameExpr { EnumMember: { } member } => member.Name,
            _ => null,
        };
        return name != null && pc.Pkg!.Types.GetByID(value.Type, out var type) && type is EnumType enumType
            && enumType.Members.Find(member => member.Name == name) is { } found
                ? new MatchCase(enumType, found)
                : null;
    }
}
