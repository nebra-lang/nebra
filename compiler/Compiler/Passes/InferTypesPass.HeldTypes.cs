using System.Collections.Immutable;
using Nebra.Compiler.Codegen;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>
/// What a place surely holds while the program runs. The checks rely on a test until the place is assigned, also
/// where a call comes in between. That call may have assigned a variable another function reaches, or a field, so
/// the generated code only relies on what still holds then, see <see cref="Expr.HeldType"/>.
/// </summary>
public sealed partial class InferTypesPass
{
    /// <summary>What <paramref name="Place"/>, which a call may change, surely holds: known until the next code runs that may change it.</summary>
    private sealed record HeldPath(AccessPath Place) : AccessPath;

    private (PreparsedFile File, VariableUsage Usage)? _variableUsage;

    /// <summary>Counts the calls checked so far, so that a part of an expression can be asked whether it has any.</summary>
    private int _otherCodeRuns;

    private VariableUsage UsageOf(PassContext pc)
    {
        if (_variableUsage is not var (file, usage) || file != pc.File)
        {
            usage = new VariableUsage(pc.Pkg!, pc.File!.Hir);
            _variableUsage = (pc.File, usage);
        }

        return usage;
    }

    /// <summary>Whether a call may change what <paramref name="path"/> holds.</summary>
    private bool ChangesInCalls(PassContext pc, AccessPath path) => path switch
    {
        SymPath variable => pc.Config.ReplMode || UsageOf(pc).ChangesInCalls(variable.Sym),
        FieldPath or IndexPath or GetterPath => true,
        _ => false,
    };

    /// <summary>Notes that code runs which may change every place a call can change.</summary>
    private void NoteOtherCode()
    {
        _otherCodeRuns++;
        _narrowed = WithoutHeld(_narrowed);
    }

    private static ImmutableDictionary<AccessPath, TypID> WithoutHeld(ImmutableDictionary<AccessPath, TypID> known) =>
        known.IsEmpty ? known : known.RemoveRange(known.Keys.Where(path => path is HeldPath));

    /// <summary>Notes what <paramref name="path"/> surely holds now, or that nothing beyond its declared type is sure.</summary>
    private ImmutableDictionary<AccessPath, TypID> Holding(PassContext pc, ImmutableDictionary<AccessPath, TypID> known, AccessPath path, TypID? held)
    {
        if (!known.ContainsKey(path) || !ChangesInCalls(pc, path)) return known;
        return held is { } type && !IsComputed(pc, path) ? known.SetItem(new HeldPath(path), type) : known.Remove(new HeldPath(path));
    }

    /// <summary>Whether reading <paramref name="path"/> runs a getter or an index operator, which may give another value every time.</summary>
    private bool IsComputed(PassContext pc, AccessPath path) => path switch
    {
        GetterPath => true,
        FieldPath field => HasAccessor(pc, ResolveAccessPathType(pc, field.Base), field.Field, type => type.Getters) || IsComputed(pc, field.Base),
        IndexPath entry => MayBeObject(pc, ResolveAccessPathType(pc, entry.Base)) || IsComputed(pc, entry.Base) || entry.Key is AccessPath key && IsComputed(pc, key),
        _ => false,
    };

    /// <summary>The type <paramref name="path"/> surely has here, which may be wider than what is known about it.</summary>
    private TypID HeldTypeOf(PassContext pc, AccessPath path)
    {
        if (!ChangesInCalls(pc, path)) return ResolveAccessPathType(pc, path);
        return _narrowed.TryGetValue(new HeldPath(path), out var held) ? held : TypeOfPlace(pc, path, HeldTypeOf);
    }

    /// <summary>The type <paramref name="expression"/>, of which only the one checked with is known, surely has. Invalid when it is the same.</summary>
    private TypID HeldTypeOf(PassContext pc, Expr expression)
    {
        switch (expression)
        {
            case ParenExpr paren:
                return paren.Inner.HeldType;
            case BinaryExpr { Op: BinaryOp.And or BinaryOp.Or or BinaryOp.NilCoalesce } choice when MayGiveAnotherType(pc, choice):
                var either = UnionOfValues(pc, new[] { choice.Left, choice.Right }.Select(operand => GetType(pc, HeldOrKnownType(pc, operand))));
                return either == expression.Type ? TypID.Invalid : either;
        }

        if (_narrowed.IsEmpty) return TypID.Invalid;

        switch (expression)
        {
            case NonNilAssertExpr { Inner.HeldType: var asserted }:
                return asserted == TypID.Invalid ? asserted : StripNil(pc, asserted);
            case NameExpr or DotAccessExpr or IndexAccessExpr when GetAccessPath(expression) is { } path && MayHaveChanged(pc, path):
                var held = Evaluate(pc, HeldTypeOf(pc, path));
                return held == expression.Type ? TypID.Invalid : held;
            default:
                return TypID.Invalid;
        }
    }

    private TypID HeldOrKnownType(PassContext pc, Expr operand) => operand.HeldType == TypID.Invalid ? FirstValue(pc, operand.Type) : operand.HeldType;

    /// <summary>
    /// Whether <paramref name="choice"/> may give a value its type leaves out: an operand may have changed since it was tested,
    /// or the left side of <c>or</c> is missing although its type says otherwise, which only <c>strict_nil</c> rules out.
    /// </summary>
    private bool MayGiveAnotherType(PassContext pc, BinaryExpr choice)
    {
        if (choice.Left.HeldType != TypID.Invalid || choice.Right.HeldType != TypID.Invalid) return true;

        return choice.Op == BinaryOp.Or && !pc.Config.Rules.StrictNil && !IsTypeAssignable(pc, choice.Type, FirstValue(pc, choice.Right.Type))
            && !Presence.IsNeverNil(pc.Types, choice.Left, strictNil: false);
    }

    /// <summary>Whether something is known about <paramref name="path"/>, or the object it is reached through, that need not hold any more.</summary>
    private bool MayHaveChanged(PassContext pc, AccessPath path)
    {
        if (_narrowed.TryGetValue(path, out var known) && HeldTypeOf(pc, path) != known) return true;

        var owner = path switch
        {
            FieldPath field => field.Base,
            IndexPath entry => entry.Base,
            GetterPath getter => getter.Base,
            _ => null,
        };
        return owner != null && MayHaveChanged(pc, owner) && StripNil(pc, HeldTypeOf(pc, owner)) != StripNil(pc, ResolveAccessPathType(pc, owner));
    }

    /// <summary>
    /// Notes that a field called <paramref name="field"/> was assigned, or an element when it is <c>null</c>. The object may be
    /// one that other places lead to as well.
    /// </summary>
    private void NoteWrite(string? field)
    {
        if (_narrowed.IsEmpty) return;
        _narrowed = _narrowed.RemoveRange(_narrowed.Keys.Where(path => path is HeldPath { Place: var place } && Writes(place)));

        bool Writes(AccessPath place) => place switch
        {
            FieldPath member => field == null || member.Field == field || Writes(member.Base),
            IndexPath => true,
            _ => false,
        };
    }

    /// <summary>Whether <paramref name="expression"/>, checked already, runs code by itself that is written elsewhere: a call, a getter or an operator.</summary>
    private bool RunsOtherCode(PassContext pc, Expr expression) => expression switch
    {
        FunctionCallExpr or MethodCallExpr or NewExpr or SuperCallExpr or AwaitExpr => true,
        DotAccessExpr { Extension: not null } or IndexAccessExpr { Extension: not null } or IndexAccessExpr { UsesIndexOperator: true } => true,
        DotAccessExpr access => IsAccessor(pc, access, type => type.Getters),
        BinaryExpr { Op: not (BinaryOp.And or BinaryOp.Or or BinaryOp.NilCoalesce) } binary => binary.Extension != null || MayBeObject(pc, binary.Left.Type) || MayBeObject(pc, binary.Right.Type),
        UnaryExpr { Op: not UnaryOp.LogicalNot } unary => unary.Extension != null || MayBeObject(pc, unary.Operand.Type),
        _ => false,
    };

    private bool MayBeObject(PassContext pc, TypID type) =>
        type != TypID.Invalid && MembersOf(pc, type).Any(member => member is ClassType { IsCompiledFromSource: true } or InterfaceType);

    private bool IsAccessor(PassContext pc, DotAccessExpr access, Func<ClassType, IReadOnlyDictionary<string, FunctionType>> accessors) =>
        HasAccessor(pc, access.Object.Type, access.FieldName.Name, accessors);

    private bool HasAccessor(PassContext pc, TypID owner, string name, Func<ClassType, IReadOnlyDictionary<string, FunctionType>> accessors) =>
        owner != TypID.Invalid && MembersOf(pc, owner).OfType<ClassType>()
            .Any(type => Type.ClassChainOf(type).Any(current => accessors(current).ContainsKey(name)));

    /// <summary>Whether the overload a call takes may be another one than <paramref name="picked"/>, because an argument may have changed since it was tested.</summary>
    private bool MayTakeAnother(PassContext pc, PickedOverload picked, CallArguments arguments, Func<CallArguments, PickedOverload?> pick)
    {
        for (var position = arguments.Receivers; position < arguments.Types.Count; position++)
        {
            if (arguments.WrittenAt(position) is not { } written || written.HeldType == TypID.Invalid) continue;

            var known = MembersOf(pc, arguments.Types[position]).Select(member => member.ID).ToHashSet();
            foreach (var member in MembersOf(pc, written.HeldType).Where(member => !known.Contains(member.ID)))
            {
                var types = arguments.Types.ToList();
                types[position] = member.ID;
                if (pick(new CallArguments(arguments.Span, arguments.Written, types, arguments.Rest, arguments.Receivers)) is { } other && other.Index != picked.Index) return true;
            }
        }

        return false;
    }
}
