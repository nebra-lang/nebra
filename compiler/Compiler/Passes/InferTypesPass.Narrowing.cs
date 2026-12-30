using System.Collections.Immutable;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// A place that holds the same value until it is assigned, so what a condition tells about it
    /// lasts that long: a variable, a field of such a place, or an entry of it under a key.
    /// </summary>
    private abstract record AccessPath;

    private sealed record SymPath(SymID Sym) : AccessPath;

    private sealed record FieldPath(AccessPath Base, string Field) : AccessPath;

    /// <summary>
    /// The entry of a list or map under a key that is a literal or a place itself, as in
    /// <c>counts[word]</c>. <paramref name="Key"/> is one or the other.
    /// </summary>
    private sealed record IndexPath(AccessPath Base, object Key) : AccessPath;

    /// <summary>
    /// Known where a condition had an outcome that what is known about a variable rules out, so that no way leads there.
    /// Such a way tells nothing about the places where it meets others.
    /// </summary>
    private sealed record ImpossibleWay : AccessPath
    {
        public static readonly ImpossibleWay Instance = new();
    }

    /// <summary>What the getter <paramref name="Getter"/> of an extension gives for the value in <paramref name="Base"/>.</summary>
    private sealed record GetterPath(AccessPath Base, ExtensionMethodNode Getter) : AccessPath;

    /// <summary>
    /// What is known about places at the statement being checked, beyond the types they are declared
    /// with. Every way through a branch or a loop has its own; where ways meet, only what all of
    /// them agree on stays, see <see cref="Meet"/>.
    /// </summary>
    private ImmutableDictionary<AccessPath, TypID> _narrowed = ImmutableDictionary<AccessPath, TypID>.Empty;

    /// <summary>What holds after a condition was true and after it was false.</summary>
    private readonly record struct Outcome(ImmutableDictionary<AccessPath, TypID> True, ImmutableDictionary<AccessPath, TypID> False);

    /// <summary>
    /// A question a condition asks about a value. Of each type the value may have, it tells the part
    /// that gives yes and the part that gives no: of <c>string?</c>, a test for <c>nil</c> gives yes
    /// for <c>nil</c> and no for <c>string</c>.
    /// </summary>
    private sealed record ValueTest(Func<Type, IEnumerable<Type>> Passing, Func<Type, IEnumerable<Type>> Failing, TypID? Fallback = null);

    /// <summary>The place <paramref name="expression"/> reads, or <c>null</c> when it computes a value, as a call does.</summary>
    private static AccessPath? GetAccessPath(Expr expression)
    {
        switch (Unparen(expression))
        {
            case NameExpr name:
                return name.Name.Sym == SymID.Invalid ? null : new SymPath(name.Name.Sym);
            case DotAccessExpr { IsOptional: false } access when GetAccessPath(access.Object) is { } owner:
                return access.Extension == null ? new FieldPath(owner, access.FieldName.Name) : new GetterPath(owner, access.Extension);
            case IndexAccessExpr access when GetAccessPath(access.Object) is { } container:
                if (Unparen(access.Index) is StringLiteralExpr text) return new FieldPath(container, text.Value);
                object? key = LiteralValue.Of(access.Index) is { } literal ? literal.Text : GetAccessPath(access.Index);
                return key == null ? null : new IndexPath(container, key);
            default:
                return null;
        }
    }

    /// <summary>What is known about the type of the place <paramref name="path"/>, at least what it is declared with.</summary>
    private TypID ResolveAccessPathType(PassContext pc, AccessPath path)
    {
        return _narrowed.TryGetValue(path, out var narrowed) ? narrowed : TypeOfPlace(pc, path, ResolveAccessPathType);
    }

    /// <summary>The type the place <paramref name="path"/> is declared with, in an object whose type <paramref name="typeOf"/> gives.</summary>
    private TypID TypeOfPlace(PassContext pc, AccessPath path, Func<PassContext, AccessPath, TypID> typeOf)
    {
        switch (path)
        {
            case SymPath variable:
                return pc.Pkg!.Syms.GetByID(variable.Sym, out var symbol) ? TypeOfSymbol(pc, symbol) : pc.Types.PrimAny.ID;
            case FieldPath field:
                return FieldOf(pc, typeOf(pc, field.Base), field.Field)?.ID ?? pc.Types.PrimAny.ID;
            case GetterPath { Getter.Signature: { } getter }:
                return getter.ReturnType.ID;
            case MatchedPath matched:
                return matched.Declared;
            case IndexPath entry:
                return ElementOf(pc, typeOf(pc, entry.Base))?.ID ?? pc.Types.PrimAny.ID;
            default:
                return pc.Types.PrimAny.ID;
        }
    }

    /// <summary>The type of the field <paramref name="name"/> of a value of <paramref name="owner"/>, <c>null</c> where it is not known.</summary>
    private Type? FieldOf(PassContext pc, TypID owner, string name)
    {
        if (!pc.Pkg!.Types.GetByID(Evaluate(pc, StripNil(pc, owner)), out var shape)) return null;
        if (shape is not UnionType union) return PropertyOf(shape, name) ?? (shape as TableMapType)?.ValueType ?? ResultOfIndexOperator(pc, shape);

        var fields = union.Types.Select(member => PropertyOf(Evaluate(pc, member), name)).ToList();
        if (fields.All(field => field == null)) return null;
        return GetType(pc, pc.Types.UnionOf(fields.Select(field => field ?? pc.Types.PrimNil)));
    }

    private Type? ElementOf(PassContext pc, TypID container)
    {
        if (!pc.Pkg!.Types.GetByID(Evaluate(pc, StripNil(pc, container)), out var type)) return null;
        return type is TableMapType map ? map.ValueType : Type.ElementTypeOf(type) ?? ResultOfIndexOperator(pc, type);
    }

    /// <summary>What the operators <c>[]</c> of <paramref name="type"/>, its own or that of an extension, give for a key.</summary>
    private Type? ResultOfIndexOperator(PassContext pc, Type type)
    {
        var own = type is ClassType classType ? CollectMethodOverloads(pc, classType, IndexOperator, staticOnly: false).Fns : [];
        if (own.Count > 0) return GetType(pc, JoinTypes(pc, own.Select(overload => overload.ReturnType)));
        return pc.Types.ExtendedTypes.Count == 0 ? null : FindExtension(pc, type, ExtensionMemberKind.Operator, IndexOperator)?.Signature?.ReturnType;
    }

    /// <summary>
    /// What the left side of the last <c>and</c> or <c>or</c> tells, and what was known in front of it. The next
    /// one of a chain has the same expression inside of its own left side and would analyze it again.
    /// </summary>
    private (Expr Condition, ImmutableDictionary<AccessPath, TypID> Known, Outcome Outcome)? _leftOfChain;

    /// <summary>The <c>and</c> and <c>or</c> whose right side runs code that may change what the left side has told.</summary>
    private readonly HashSet<BinaryExpr> _runOtherCodeRight = new(ReferenceEqualityComparer.Instance);

    private Outcome AnalyzeLeftOfChain(PassContext pc, Expr left)
    {
        var outcome = AnalyzeCondition(pc, left);
        _leftOfChain = (Unparen(left), _narrowed, outcome);
        return outcome;
    }

    /// <summary>
    /// What the condition <paramref name="condition"/> tells about the places it asks for, in both
    /// outcomes. The condition has been typed already.
    /// </summary>
    private Outcome AnalyzeCondition(PassContext pc, Expr condition)
    {
        condition = Unparen(condition);
        if (_leftOfChain is var (analyzed, known, analysis) && analyzed == condition && known == _narrowed) return analysis;

        switch (condition)
        {
            case UnaryExpr { Op: UnaryOp.LogicalNot } negation:
            {
                var inner = AnalyzeCondition(pc, negation.Operand);
                return new Outcome(inner.False, inner.True);
            }
            case BinaryExpr { Op: BinaryOp.And } both:
            {
                var left = AnalyzeCondition(pc, both.Left);
                var right = Knowing(left.True, () => AnalyzeRight(pc, both));
                return new Outcome(right.True, CanBeFalsy(pc, FirstValue(pc, both.Right.Type)) ? Meet(pc, left.False, right.False) : left.False);
            }
            case BinaryExpr { Op: BinaryOp.Or } either:
            {
                var left = AnalyzeCondition(pc, either.Left);
                var right = Knowing(left.False, () => AnalyzeRight(pc, either));
                return new Outcome(Meet(pc, left.True, right.True), right.False);
            }
            case TypeCheckExpr check when check.TargetType.ResolvedType != TypID.Invalid:
                return Ask(pc, check.Inner, TypeTest(pc, check.TargetType.ResolvedType));
            case InstanceOfExpr check when TestedClass(pc, check) is { } tested:
                return Ask(pc, check.Inner, TypeTest(pc, tested));
            case FunctionCallExpr or MethodCallExpr when PredicateOf(pc, condition) is var (subject, predicate):
                return Ask(pc, subject, TypeTest(pc, predicate.TargetType.ID));
            case BinaryExpr { Op: BinaryOp.Eq or BinaryOp.Neq } comparison:
            {
                var outcome = AnalyzeComparison(pc, comparison);
                return comparison.Op == BinaryOp.Eq ? outcome : new Outcome(outcome.False, outcome.True);
            }
            default:
                return Ask(pc, condition, Truthiness(pc));
        }
    }

    private Outcome AnalyzeRight(PassContext pc, BinaryExpr chained)
    {
        var outcome = AnalyzeCondition(pc, chained.Right);
        return _runOtherCodeRight.Contains(chained) ? new Outcome(WithoutHeld(outcome.True), WithoutHeld(outcome.False)) : outcome;
    }

    /// <summary>Runs <paramref name="action"/> with <paramref name="known"/> in place of what is known now.</summary>
    private T Knowing<T>(ImmutableDictionary<AccessPath, TypID> known, Func<T> action)
    {
        var (enclosing, runs) = (_narrowed, _otherCodeRuns);
        _narrowed = known;
        try
        {
            return action();
        }
        finally
        {
            _narrowed = runs == _otherCodeRuns ? enclosing : WithoutHeld(enclosing);
        }
    }

    private TypID? TestedClass(PassContext pc, InstanceOfExpr check)
    {
        var tested = check.TargetType?.ResolvedType ?? TypID.Invalid;
        if (tested == TypID.Invalid) tested = LookupSymbolType(pc, check.ClassName.Sym);
        if (GetType(pc, tested) is ClassTableType { Class: var classType }) tested = classType.ID;
        return tested == TypID.Invalid || tested == pc.Types.PrimAny.ID ? null : tested;
    }

    /// <summary>
    /// The argument a call to a type predicate, a function returning <c>param is Type</c>, tells
    /// something about, and what it tells. <c>null</c> for any other call.
    /// </summary>
    private (Expr Subject, TypePredicate Predicate)? PredicateOf(PassContext pc, Expr call)
    {
        if (call is FunctionCallExpr function)
        {
            if (!pc.Pkg!.Types.GetByID(function.Callee.Type, out var callee) || callee is not FunctionType { Predicate: { } predicate } signature) return null;
            var index = signature.ParamNames.IndexOf(predicate.ParamName);
            return index >= 0 && index < function.Arguments.Count ? (function.Arguments[index], predicate) : null;
        }

        if (call is not MethodCallExpr method || !pc.Pkg!.Types.GetByID(method.Object.Type, out var receiver)) return null;
        if (ResolveMethodOnType(pc, receiver, method.MethodName.Name) is not { Predicate: { } told } called) return null;

        var position = called.ParamNames.IndexOf(told.ParamName) - (StartsWithSelfParam(called) ? 1 : 0);
        if (position == -1) return (method.Object, told);
        return position >= 0 && position < method.Arguments.Count ? (method.Arguments[position], told) : null;
    }

    /// <summary>What <c>left == right</c> tells about either side.</summary>
    private Outcome AnalyzeComparison(PassContext pc, BinaryExpr comparison)
    {
        var (left, right) = (Unparen(comparison.Left), Unparen(comparison.Right));
        if ((AskedForTypeName(pc, left, right) ?? AskedForTypeName(pc, right, left)) is var (subject, test)) return Ask(pc, subject, test);
        if (GetAccessPath(left) != null && EqualityTest(pc, right) is { } equalsRight) return Ask(pc, left, equalsRight);
        if (GetAccessPath(right) != null && EqualityTest(pc, left) is { } equalsLeft) return Ask(pc, right, equalsLeft);
        return new Outcome(_narrowed, _narrowed);
    }

    /// <summary>
    /// The value <c>type(value) == "string"</c> asks for, and the test it makes; the same for
    /// <c>typeof value</c>. <c>null</c> when <paramref name="question"/> is something else.
    /// </summary>
    private (Expr Subject, ValueTest Test)? AskedForTypeName(PassContext pc, Expr question, Expr answer)
    {
        if (answer is not StringLiteralExpr name) return null;

        switch (question)
        {
            case TypeOfExpr typeOf:
                return (typeOf.Inner, TypeNameTest(pc, name.Value, NebraTypeNames));
            case FunctionCallExpr { Callee: NameExpr { Name: { Name: "type" } function }, Arguments: [var subject] }
                when pc.Pkg!.Syms.GetByID(function.Sym, out var symbol) && symbol.Flags.HasFlag(SymbolFlags.External):
                return (subject, TypeNameTest(pc, name.Value, LuaTypeNames));
            default:
                return null;
        }
    }

    /// <summary>
    /// What is known once <paramref name="test"/> was made on <paramref name="subject"/>. A test of
    /// a field also tells which members of a union the value holding it can be:
    /// <c>shape.kind == "circle"</c> leaves those whose <c>kind</c> may be <c>"circle"</c>. An outcome that what is
    /// known rules out means that the place was changed elsewhere, such as by a call, so its declared type counts there.
    /// </summary>
    private Outcome Ask(PassContext pc, Expr subject, ValueTest test)
    {
        var outcome = new Outcome(_narrowed, _narrowed);
        var (neverPasses, neverFails) = (false, false);
        for (var path = GetAccessPath(subject); path != null;)
        {
            var current = ResolveAccessPathType(pc, path);
            var (passing, failing) = Split(pc, current, test);
            if ((passing == null || failing == null) && _narrowed.ContainsKey(path))
            {
                var declared = Split(pc, DeclaredTypeOf(pc, path), test);
                if (path is SymPath && !ChangesInCalls(pc, path)) (neverPasses, neverFails) = (RulesOut(passing, declared.Passing), RulesOut(failing, declared.Failing));
                (passing, failing) = (passing ?? declared.Passing, failing ?? declared.Failing);
            }

            passing ??= test.Fallback;
            var (sure, not) = ChangesInCalls(pc, path) ? Split(pc, HeldTypeOf(pc, path), test) : (null, null);
            outcome = new Outcome(Holding(pc, With(outcome.True, path, current, passing), path, sure), Holding(pc, With(outcome.False, path, current, failing), path, not));
            if (path is not FieldPath field || !pc.Pkg!.Types.GetByID(ResolveAccessPathType(pc, field.Base), out var owner) || owner is not UnionType) break;

            test = FieldTest(pc, field.Field, test);
            path = field.Base;
        }

        return new Outcome(neverPasses ? Impossible(outcome.True) : outcome.True, neverFails ? Impossible(outcome.False) : outcome.False);

        bool RulesOut(TypID? known, TypID? declared) => known == null && declared != null && declared != pc.Types.PrimNil.ID;

        ImmutableDictionary<AccessPath, TypID> Impossible(ImmutableDictionary<AccessPath, TypID> known) => known.SetItem(ImpossibleWay.Instance, TypID.Invalid);
    }

    private static ImmutableDictionary<AccessPath, TypID> With(ImmutableDictionary<AccessPath, TypID> known, AccessPath path, TypID current, TypID? narrowed) =>
        narrowed is { } type && type != current ? known.SetItem(path, type) : known;

    /// <summary>
    /// Splits <paramref name="type"/> into what it is when <paramref name="test"/> gives yes and when
    /// it gives no; <c>null</c> for an outcome no value of the type leads to.
    /// </summary>
    private (TypID? Passing, TypID? Failing) Split(PassContext pc, TypID type, ValueTest test)
    {
        var members = MembersOf(pc, type).Select(member => Evaluate(pc, member)).ToList();
        return (Join(members.SelectMany(test.Passing)), Join(members.SelectMany(test.Failing)));

        TypID? Join(IEnumerable<Type> parts)
        {
            var distinct = parts.DistinctBy(part => part.ID).ToList();
            return distinct.Count switch
            {
                0 => null,
                1 => distinct[0].ID,
                _ => distinct.Any(part => part.Kind == TypeKind.PrimitiveAny) ? pc.Types.PrimAny.ID : pc.Types.UnionOf(distinct),
            };
        }
    }

    /// <summary>
    /// The test <c>value is Type</c> makes: a value of a type below <paramref name="target"/> keeps
    /// that type, one of a type above it becomes the target, and any other cannot pass.
    /// </summary>
    private ValueTest TypeTest(PassContext pc, TypID target)
    {
        var tested = MembersOf(pc, target).ToList();
        return new ValueTest(
            member => IsKept(member) ? [member] : tested.Where(part => CanBecome(pc, member, part)),
            member => IsKept(member) ? [] : [member],
            target);

        bool IsKept(Type member) => member.Kind == TypeKind.PrimitiveNil ? tested.Any(part => part.Kind == TypeKind.PrimitiveNil) : member.ID == target
            || member.Kind is not (TypeKind.PrimitiveAny or TypeKind.PrimitiveFunction) && !IsAnyTable(member) && IsTypeAssignable(pc, target, member.ID);
    }

    /// <summary>Whether a value of <paramref name="declared"/> may turn out to be of <paramref name="target"/>, a class below it or one implementing it as well.</summary>
    private bool CanBecome(PassContext pc, Type declared, Type target)
    {
        if (declared.Kind is TypeKind.PrimitiveAny or TypeKind.TypeParameter || IsTypeAssignable(pc, declared.ID, target.ID)) return true;
        return declared is InterfaceType && target is InterfaceType or ClassType { IsSealed: false }
            || declared is ClassType { IsSealed: false } && target is InterfaceType;
    }

    /// <summary>
    /// The test a value on its own makes, as in <c>if name then</c>: <c>nil</c> and <c>false</c> fail
    /// it, <c>boolean</c> and values of unknown type may do either, and all others pass.
    /// </summary>
    private static ValueTest Truthiness(PassContext pc) => new(
        member => member.Kind == TypeKind.PrimitiveNil || IsFalse(member) ? [] : [member],
        member => member.Kind == TypeKind.PrimitiveNil || MayBeFalse(member) ? [member] : []);

    private static bool IsFalse(Type type) => type is LiteralType { Value: { Kind: LiteralKind.Boolean, Text: "false" } };

    /// <summary>
    /// The test <c>== value</c> makes where <paramref name="value"/> is <c>nil</c>, a literal or a
    /// member of an enum; <c>null</c> for any other value, which tells nothing about a type.
    /// </summary>
    private ValueTest? EqualityTest(PassContext pc, Expr value)
    {
        if (value is NilLiteralExpr)
            return new ValueTest(member => member.Kind is TypeKind.PrimitiveNil ? [member] : member.Kind is TypeKind.PrimitiveAny ? [pc.Types.PrimNil] : [],
                member => member.Kind == TypeKind.PrimitiveNil ? [] : [member]);

        var isLiteral = LiteralValue.Of(value) != null;
        if (!isLiteral && value is not (NameExpr { EnumMember: not null } or DotAccessExpr)) return null;
        if (!pc.Pkg!.Types.GetByID(isLiteral ? pc.Types.LiteralOf(LiteralValue.Of(value)!).ID : value.Type, out var type)) return null;
        if (!isLiteral && type is not EnumType) return null;

        return new ValueTest(
            member => member.Kind is TypeKind.PrimitiveAny or TypeKind.TypeParameter || IsTypeAssignable(pc, member.ID, type.ID) || EqualsByOperator(pc, member, type) ? [member] : [],
            member => member is LiteralType && member.ID == type.ID ? [] : [member]);
    }

    /// <summary>The test of the field <paramref name="name"/> as a test of the value holding it.</summary>
    private ValueTest FieldTest(PassContext pc, string name, ValueTest test)
    {
        return new ValueTest(owner => Holds(owner, test.Passing) ? [owner] : [], owner => Holds(owner, test.Failing) ? [owner] : []);

        bool Holds(Type owner, Func<Type, IEnumerable<Type>> outcome)
        {
            if (owner.Kind == TypeKind.PrimitiveNil) return false;
            var field = FieldOf(pc, owner.ID, name);
            return owner.Kind == TypeKind.PrimitiveAny || field == null && Type.FieldNamesOf(owner) == null
                || MembersOf(pc, field?.ID ?? pc.Types.PrimNil.ID).Any(member => outcome(Evaluate(pc, member)).Any());
        }
    }

    /// <summary>
    /// The test comparing the name of a type with <paramref name="name"/> makes, with
    /// <paramref name="namesOf"/> giving the names a value of a type may have.
    /// </summary>
    private static ValueTest TypeNameTest(PassContext pc, string name, Func<Type, string[]> namesOf)
    {
        var unknown = name switch
        {
            "string" => pc.Types.PrimString,
            "number" => pc.Types.PrimNumber,
            "boolean" => pc.Types.PrimBool,
            "nil" => pc.Types.PrimNil,
            "function" => pc.Types.PrimFunction,
            "thread" => pc.Types.PrimThread,
            "userdata" => pc.Types.PrimUserdata,
            "table" when pc.Types.GetByID(pc.Types.MapOf(pc.Types.PrimAny, pc.Types.PrimAny), out var table) => table,
            _ => null,
        };
        return new ValueTest(
            member => IsOpen(member) ? [unknown ?? member] : namesOf(member) is var names && (names.Length == 0 || names.Contains(name)) ? [member] : [],
            member => !IsOpen(member) && namesOf(member) is [var only] && only == name ? [] : [member],
            unknown?.ID);

        static bool IsOpen(Type type) => type.Kind is TypeKind.PrimitiveAny or TypeKind.TypeParameter;
    }

    private static readonly string[] AllLuaTypeNames = ["nil", "string", "number", "boolean", "function", "thread", "userdata", "table"];

    /// <summary>
    /// What <c>type</c> may return for a value of <paramref name="type"/>. A class or interface
    /// declared for the host may just as well be userdata.
    /// </summary>
    private static string[] LuaTypeNames(Type type) => type switch
    {
        LiteralType literal => LuaTypeNames(literal.BaseType),
        EnumType enumeration => LuaTypeNames(enumeration.BaseType),
        FunctionType => ["function"],
        ClassType { IsCompiledFromSource: true } or ClassTableType { Class.IsCompiledFromSource: true } or StructType or TableArrayType or TableMapType => ["table"],
        ClassType or ClassTableType or InterfaceType => ["table", "userdata"],
        _ => type.Kind switch
        {
            TypeKind.PrimitiveNil => ["nil"],
            TypeKind.PrimitiveString => ["string"],
            TypeKind.PrimitiveNumber => ["number"],
            TypeKind.PrimitiveBool or TypeKind.Predicate => ["boolean"],
            TypeKind.PrimitiveFunction => ["function"],
            TypeKind.PrimitiveThread => ["thread"],
            TypeKind.PrimitiveUserdata => ["userdata"],
            _ => AllLuaTypeNames,
        },
    };

    /// <summary>
    /// What <c>typeof</c> may return for a value of <paramref name="type"/>: the same as <c>type</c>,
    /// except for an object, which gives the name of its own class, and an enum. Empty when that may
    /// be any name.
    /// </summary>
    private static string[] NebraTypeNames(Type type) => type is ClassType or InterfaceType or EnumType ? [] : LuaTypeNames(type);

    /// <summary>
    /// What is known where two ways through the code meet: the places both know something about, of
    /// either type.
    /// </summary>
    private static ImmutableDictionary<AccessPath, TypID> Meet(PassContext pc, ImmutableDictionary<AccessPath, TypID> one, ImmutableDictionary<AccessPath, TypID> other)
    {
        if (ReferenceEquals(one, other)) return one;
        if (one.ContainsKey(ImpossibleWay.Instance) != other.ContainsKey(ImpossibleWay.Instance)) return one.ContainsKey(ImpossibleWay.Instance) ? other : one;

        var met = ImmutableDictionary.CreateBuilder<AccessPath, TypID>();
        foreach (var (path, type) in one)
        {
            if (!other.TryGetValue(path, out var second)) continue;
            met[path] = type == second ? type
                : pc.Types.GetByID(type, out var first) && pc.Types.GetByID(second, out var last) ? pc.Types.UnionOf([first, last])
                : pc.Types.PrimAny.ID;
        }

        return met.ToImmutable();
    }

    /// <summary>
    /// What is known after one of several ways was taken, given by what each knows at its end. Ways
    /// that leave the block are not among them; without any other nothing after them runs.
    /// </summary>
    private void ContinueFrom(PassContext pc, List<ImmutableDictionary<AccessPath, TypID>> ends)
    {
        if (ends.Count > 0) _narrowed = ends.Aggregate((one, other) => Meet(pc, one, other));
    }

    /// <summary>
    /// Notes that <paramref name="path"/> was assigned a value of type <paramref name="assigned"/>:
    /// what was known about it and everything reached through it is over. Where the place takes
    /// several types, the value tells which one it holds now.
    /// </summary>
    private void Assign(PassContext pc, AccessPath path, TypID assigned)
    {
        _narrowed = Without(_narrowed, path);
        var declared = ResolveAccessPathType(pc, path);
        if (assigned == TypID.Invalid || !pc.Pkg!.Types.GetByID(declared, out var type) || type is not UnionType union) return;

        var values = MembersOf(pc, assigned).ToList();
        if (values.Any(value => value.Kind == TypeKind.PrimitiveAny)) return;

        var held = union.Types.Where(member => values.Any(value => IsTypeAssignable(pc, member.ID, value.ID))).ToList();
        if (values.Any(value => !held.Any(member => IsTypeAssignable(pc, member.ID, value.ID)))) return;
        var known = held.Count == 1 ? held[0].ID : pc.Types.UnionOf(held);
        _narrowed = Holding(pc, With(_narrowed, path, declared, known), path, known);
    }

    /// <summary>The same inside of a try statement, whose handlers may run right after it.</summary>
    private void NoteAssignment(PassContext pc, AccessPath path, TypID assigned)
    {
        Assign(pc, path, assigned);
        if (_handlers > 0) _stops.Add(_narrowed);
    }

    /// <summary>
    /// Notes that <c>++</c> or <c>~~</c> gave <paramref name="target"/> a value of type <paramref name="assigned"/>. As a part of
    /// a condition, it may do so after the test of a place that depends on it.
    /// </summary>
    private void NoteStep(PassContext pc, Expr target, TypID assigned)
    {
        if (GetAccessPath(target) is not { } place) return;
        if (_narrowed.Keys.Any(path => DependsOn(path, place))) _otherCodeRuns++;
        if (target is not NameExpr) NoteWrite((target as DotAccessExpr)?.FieldName.Name);
        NoteAssignment(pc, place, assigned);
    }

    private static ImmutableDictionary<AccessPath, TypID> Without(ImmutableDictionary<AccessPath, TypID> known, AccessPath assigned) =>
        known.IsEmpty ? known : known.RemoveRange(known.Keys.Where(path => DependsOn(path, assigned)));

    /// <summary>Whether <paramref name="path"/> is <paramref name="other"/>, or is reached through it.</summary>
    private static bool DependsOn(AccessPath path, AccessPath other) => path == other || path switch
    {
        FieldPath field => DependsOn(field.Base, other),
        GetterPath getter => DependsOn(getter.Base, other),
        IndexPath entry => DependsOn(entry.Base, other) || entry.Key is AccessPath key && DependsOn(key, other),
        HeldPath held => DependsOn(held.Place, other),
        _ => false,
    };

    /// <summary>
    /// Forgets what is known about the places <paramref name="nodes"/> assign: at the start of a
    /// loop it may have run before, and at a handler it may have stopped anywhere. The calls among them may have
    /// changed others.
    /// </summary>
    private void ForgetAssignedIn(IEnumerable<Node?> nodes)
    {
        if (_narrowed.IsEmpty) return;
        foreach (var path in nodes.OfType<Node>().SelectMany(AssignedIn)) _narrowed = Without(_narrowed, path);
        _narrowed = WithoutHeld(_narrowed);
    }

    /// <summary>The places assigned beneath a statement, of the statements already asked for.</summary>
    private readonly Dictionary<Node, List<AccessPath>> _assignedPaths = new(ReferenceEqualityComparer.Instance);

    private List<AccessPath> AssignedIn(Node node)
    {
        if (_assignedPaths.TryGetValue(node, out var known)) return known;

        var targets = node switch
        {
            AssignStmt assignment => assignment.Targets,
            IncDecExpr increment => [increment.Target],
            _ => new List<Expr>(),
        };
        var paths = targets.Select(GetAccessPath).OfType<AccessPath>().Concat(NodeTree.Children(node).SelectMany(AssignedIn)).Distinct().ToList();
        if (node is Stmt) _assignedPaths[node] = paths;
        return paths;
    }

    /// <summary>
    /// Runs <paramref name="body"/>, the body of a function written where something is known about
    /// the places around it. It may run at any time, so it only relies on what is known about places
    /// that keep their value in the whole file. What it assigns itself happens then, not here.
    /// </summary>
    private void InFunction(PassContext pc, Action body)
    {
        var (enclosing, handlers, jumps) = (_narrowed, _handlers, _jumps.Count);
        _handlers = 0;
        if (!enclosing.IsEmpty)
        {
            var file = pc.File!.Hir;
            ForgetAssignedIn(file.Return == null ? file.Body : [.. file.Body, file.Return]);
        }

        try
        {
            body();
        }
        finally
        {
            (_narrowed, _handlers) = (enclosing, handlers);
            _jumps.RemoveRange(jumps, _jumps.Count - jumps);
        }
    }

    private void ResolveIf(PassContext pc, IfStmt statement)
    {
        var branches = statement.ElseIfs.Select(branch => (branch.Condition, branch.Body)).Prepend((statement.Condition, statement.Body));
        var ends = new List<ImmutableDictionary<AccessPath, TypID>>();
        foreach (var (condition, body) in branches)
        {
            if (condition == null)
            {
                ResolveStmts(pc, body);
                continue;
            }

            SynthesizeExpr(pc, condition);
            var outcome = AnalyzeCondition(pc, condition);
            _narrowed = outcome.True;
            ResolveBranch(pc, body, ends);
            _narrowed = outcome.False;
        }

        ResolveBranch(pc, statement.ElseBody ?? [], ends);
        ContinueFrom(pc, ends);
        if (statement.Condition != null) CheckExhaustiveMatch(pc, statement);
    }

    private void ResolveBranch(PassContext pc, List<Stmt> body, List<ImmutableDictionary<AccessPath, TypID>> ends)
    {
        ResolveStmts(pc, body);
        if (ReachesEnd(pc, body)) ends.Add(_narrowed);
    }

    private void ResolveMatch(PassContext pc, MatchStmt match)
    {
        var scrutinee = FirstValue(pc, SynthesizeExpr(pc, match.Scrutinee));
        var ends = new List<ImmutableDictionary<AccessPath, TypID>>();
        foreach (var arm in match.Arms)
        {
            var next = EnterArm(pc, match.Scrutinee, ref scrutinee, arm.Pattern, arm.Guard);
            ResolveBranch(pc, arm.Body, ends);
            _narrowed = next;
        }

        CheckExhaustiveMatch(pc, match);
        if (match.Arms.All(arm => arm.Pattern.Kind != MatchPatternKind.Wildcard || arm.Guard != null) && !_handlingEveryCase.Contains(match)) ends.Add(_narrowed);
        ContinueFrom(pc, ends);
    }

    private TypID InferMatchExpr(PassContext pc, MatchExpr match)
    {
        var scrutinee = FirstValue(pc, SynthesizeExpr(pc, match.Scrutinee));
        var (enclosing, runs) = (_narrowed, _otherCodeRuns);
        var expected = ExpectedTypeOf(match);
        var values = new List<Type>();
        foreach (var arm in match.Arms)
        {
            var next = EnterArm(pc, match.Scrutinee, ref scrutinee, arm.Pattern, arm.Guard);
            values.Add(GetType(pc, FirstValue(pc, SynthesizeFor(pc, arm.Value, expected))));
            _narrowed = next;
        }

        _narrowed = runs == _otherCodeRuns ? enclosing : WithoutHeld(enclosing);
        if (!CheckExhaustiveMatch(pc, match) && pc.Config.Rules.StrictNil) values.Add(pc.Types.PrimNil);

        var given = values.Where(value => value.Kind != TypeKind.PrimitiveNever).DistinctBy(value => value.ID).ToList();
        if (given.Count == 0) return values.Count > 0 ? pc.Types.PrimNever.ID : pc.Types.PrimAny.ID;
        if (given.Any(value => value.Kind == TypeKind.PrimitiveAny)) return pc.Types.PrimAny.ID;
        var joined = given.Skip(1).Aggregate((Type?)given[0], (known, value) => known == null ? null : JoinedTables(pc, known, value));
        return joined?.ID ?? pc.Types.UnionOf(given);
    }

    /// <summary>
    /// Checks the pattern and guard of an arm, and gives its binding the type the pattern leaves of
    /// <paramref name="remaining"/>, the types the arms before let through. Afterwards what is known
    /// is that the arm was chosen; what is returned holds in the arms after it.
    /// </summary>
    private ImmutableDictionary<AccessPath, TypID> EnterArm(PassContext pc, Expr scrutinee, ref TypID remaining, MatchPattern pattern, Expr? guard)
    {
        pattern.Comparison = null;
        var test = PatternTest(pc, scrutinee, pattern);
        var (passing, failing) = test == null ? (remaining, remaining) : Split(pc, remaining, test);
        if (passing == null) passing = Split(pc, DeclaredTypeOf(pc, scrutinee), test!).Passing ?? test!.Fallback;
        var outcome = test == null ? new Outcome(_narrowed, _narrowed) : Ask(pc, scrutinee, test);
        if (pattern.Binding is { } binding && binding.Sym != SymID.Invalid) pc.Pkg!.Syms.SetType(binding.Sym, passing ?? remaining);

        var next = guard == null ? outcome.False : _narrowed;
        _narrowed = GetAccessPath(scrutinee) == null && passing is { } matched && ContainsTypeParameter(GetType(pc, remaining))
            ? outcome.True.SetItem(new MatchedPath(remaining), matched)
            : outcome.True;
        if (guard != null)
        {
            var runs = _otherCodeRuns;
            SynthesizeExpr(pc, guard);
            _narrowed = AnalyzeCondition(pc, guard).True;
            if (runs != _otherCodeRuns) next = WithoutHeld(next);
        }
        else if (failing != null)
        {
            remaining = failing.Value;
        }

        return next;
    }

    /// <summary>
    /// The test <paramref name="pattern"/> makes of <paramref name="scrutinee"/>, reporting a pattern
    /// no value of the type it is declared with matches. <c>null</c> for a pattern every value
    /// matches or one that tells nothing.
    /// </summary>
    private ValueTest? PatternTest(PassContext pc, Expr scrutinee, MatchPattern pattern)
    {
        var declared = DeclaredTypeOf(pc, scrutinee);
        if (pattern.Kind == MatchPatternKind.TypeBinding && pattern.TypeRef is { } type)
        {
            CheckPatternFits(pc, declared, type.ResolvedType, pattern.Span);
            NoteGenericTypeCheck(pc, type, type.Span);
            return type.ResolvedType == TypID.Invalid ? null : TypeTest(pc, type.ResolvedType);
        }

        if (pattern.ValueExpr is not { } value) return null;

        var matched = FirstValue(pc, scrutinee.Type);
        var valueType = NamesEnumMember(value) ? SynthesizeOperand(pc, value, matched, BinaryOp.Eq) : SynthesizeOne(pc, value, matched);
        if (value is NameExpr { IsUnresolved: true, Enum: null } name) _patternNames[name] = TypeName(pc, declared) is { Length: <= LongestTypeInHelp } shown ? shown : "any";
        if (!TryComparePattern(pc, pattern, scrutinee, value) && Unparen(value) is not NilLiteralExpr) CheckPatternFits(pc, declared, valueType, value.Span);
        return EqualityTest(pc, Unparen(value));
    }

    /// <summary>
    /// Checks <c>guard condition else ...</c>. What follows only runs when the condition is true.
    /// </summary>
    private void ResolveGuard(PassContext pc, GuardStmt guard)
    {
        SynthesizeExpr(pc, guard.Condition);
        var outcome = AnalyzeCondition(pc, guard.Condition);
        _narrowed = outcome.False;
        ResolveReturn(pc, guard, guard.ElseExpr != null ? [guard.ElseExpr] : []);
        _narrowed = outcome.True;
    }
}
