using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Values of a type parameter whose type a test has told. After <c>if value is string then</c>, a <c>value: T</c> is
/// a <c>string</c> and still a <c>T</c>, and so are copies of it and what is built from it, such as a list.
/// </summary>
public sealed partial class InferTypesPass
{
    /// <summary>A matched value that is no place itself, declared as <paramref name="Declared"/>. In an arm its pattern tells what it is.</summary>
    private sealed record MatchedPath(TypID Declared) : AccessPath;

    private bool _ignoresToldParameters;

    /// <summary>
    /// Whether a test has told here that a value of the type parameter <paramref name="typeParameter"/> is a <paramref name="type"/>,
    /// so that values of that type fit it.
    /// </summary>
    private bool IsToldToBe(PassContext pc, TypID typeParameter, TypID type)
    {
        if (_ignoresToldParameters || type == pc.Types.PrimNil.ID) return false;

        return _narrowed.Any(known => MembersOf(pc, known.Value).Any(member => member.ID != typeParameter && member.Kind is not (TypeKind.PrimitiveAny or TypeKind.PrimitiveNil)
                && IsTypeAssignable(pc, member.ID, type))
            && MembersOf(pc, DeclaredTypeOf(pc, known.Key)).Any(member => member.ID == typeParameter));
    }

    /// <summary>The type of the place <paramref name="path"/> without what is known about it alone.</summary>
    private TypID DeclaredTypeOf(PassContext pc, AccessPath path) => Knowing(_narrowed.Remove(path), () => ResolveAccessPathType(pc, path));

    /// <summary>
    /// Whether <paramref name="value"/>, or a part of it, only fits <paramref name="expected"/> because of what a test told
    /// about another value of a type parameter: one made on the spot, such as <c>"text"</c>, never is the value tested.
    /// </summary>
    private bool OnlyFitsTestedValue(PassContext pc, TypID expected, TypID actual, Expr value)
    {
        if (_fixedTypeParams.Count == 0 || _narrowed.IsEmpty) return false;

        var parts = PartsWithin(pc, value, expected).Where(part => part.Part.Type != TypID.Invalid).ToList();
        if (parts.Count > 0) return parts.Exists(part => OnlyFitsTestedValue(pc, part.Expected, FirstValue(pc, part.Part.Type), part.Part));
        return GetType(pc, StripNil(pc, expected)) is TypeParameterType && IsMadeHere(pc, value) && !FitsUntold(pc, expected, actual);
    }

    /// <summary>
    /// The type of <paramref name="value"/>, found to be <paramref name="type"/>, where <paramref name="expected"/> is wanted.
    /// It is that type if it only fits it because of what a test told, which nobody knows any more once the place is left.
    /// </summary>
    private TypID AsTypeParameter(PassContext pc, Expr value, TypID expected, TypID type)
    {
        if (_fixedTypeParams.Count == 0 || _narrowed.IsEmpty || expected == TypID.Invalid || type == TypID.Invalid) return type;
        if (!ContainsTypeParameter(GetType(pc, expected)) || GetType(pc, type) is TupleType or VariadicType || PartsWithin(pc, value, expected).Any()) return type;
        if (!IsTypeAssignable(pc, expected, type) || FitsUntold(pc, expected, type) || OnlyFitsTestedValue(pc, expected, type, value)) return type;

        value.Type = IsNullable(pc, type) ? expected : StripNil(pc, expected);
        return value.Type;
    }

    /// <summary>Whether <paramref name="value"/> chooses between values one of which may be a tested one of a type parameter.</summary>
    private bool MayChooseTested(Expr value) => _fixedTypeParams.Count > 0
        && Unparen(value) is MatchExpr or BinaryExpr { Op: BinaryOp.And or BinaryOp.Or or BinaryOp.NilCoalesce };

    /// <summary>Whether <paramref name="actual"/> fits <paramref name="expected"/> without what tests told about values of type parameters.</summary>
    private bool FitsUntold(PassContext pc, TypID expected, TypID actual)
    {
        _ignoresToldParameters = true;
        try
        {
            return IsTypeAssignable(pc, expected, actual);
        }
        finally
        {
            _ignoresToldParameters = false;
        }
    }

    private bool IsMadeHere(PassContext pc, Expr value) => value switch
    {
        BinaryExpr or UnaryExpr or InterpolatedStringExpr or TableConstructorExpr or FunctionDefExpr or NewExpr => true,
        MethodCallExpr call => Type.MethodLibraryOf(GetType(pc, FirstValue(pc, call.Object.Type))) != null,
        _ => LiteralValue.Of(value) != null,
    };
}
