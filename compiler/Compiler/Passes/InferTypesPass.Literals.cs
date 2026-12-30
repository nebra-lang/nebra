using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// The declared return type of the function whose body is being checked, so a literal it
    /// returns can keep its literal type; <see cref="TypID.Invalid"/> where there is none.
    /// </summary>
    private TypID _declaredReturn = TypID.Invalid;

    /// <summary>
    /// <paramref name="type"/> with its <c>keyof</c> and indexed access types worked out as far as
    /// what they refer to is known: <c>keyof Events</c> becomes the union of the names of the
    /// fields of <c>Events</c>, <c>Events["user:login"]</c> the type of that field.
    /// </summary>
    private Type Evaluate(PassContext pc, Type type)
    {
        return type switch
        {
            KeyOfType keyOf => EvaluateKeyOf(pc, keyOf),
            UtilityType utility => EvaluateUtility(pc, utility),
            IndexedAccessType indexed => EvaluateIndexedAccess(pc, indexed),
            UnionType union when union.Types.Any(member => member is KeyOfType or IndexedAccessType) => EvaluateUnion(pc, union),
            _ => type,
        };
    }

    private Type EvaluateUnion(PassContext pc, UnionType union)
    {
        var members = union.Types.Select(member => Evaluate(pc, member)).ToList();
        return members.Zip(union.Types).All(pair => ReferenceEquals(pair.First, pair.Second))
            ? union
            : GetType(pc, pc.Types.UnionOf(members));
    }

    private TypID Evaluate(PassContext pc, TypID type) =>
        pc.Pkg!.Types.GetByID(type, out var resolved) ? Evaluate(pc, resolved).ID : type;

    private Type EvaluateKeyOf(PassContext pc, KeyOfType keyOf)
    {
        var target = Evaluate(pc, keyOf.Target);
        var names = Type.PublicFieldNamesOf(target);
        if (names == null) return ContainsTypeParameter(target) ? keyOf : pc.Types.PrimAny;

        var literals = names.Select(name => (Type)pc.Types.LiteralOf(LiteralValue.Of(name))).ToList();
        return literals.Count switch
        {
            0 => pc.Types.PrimNever,
            1 => literals[0],
            _ => GetType(pc, pc.Types.UnionOf(literals)),
        };
    }

    /// <summary>
    /// The struct type a utility type stands for once its target is known: the fields of the
    /// target, all of them made optional or required, or those its keys pick or omit. A type
    /// parameter bounded by a class stands for the fields of that class.
    /// </summary>
    private Type EvaluateUtility(PassContext pc, UtilityType utility)
    {
        var target = FieldsOfBound(pc, Evaluate(pc, utility.Target));
        var names = Type.PublicFieldNamesOf(target);
        if (names == null) return ContainsTypeParameter(target) ? utility : pc.Types.PrimAny;

        IEnumerable<string> selected = names;
        if (utility.Keys != null)
        {
            var keys = LiteralKeys(Evaluate(pc, utility.Keys));
            if (keys == null) return ContainsTypeParameter(utility.Keys) ? utility : pc.Types.PrimAny;
            selected = utility.Utility == UtilityKind.Pick ? names.Where(keys.Contains) : names.Where(name => !keys.Contains(name));
        }

        var fields = selected.Select(name =>
        {
            var type = Type.FieldTypeOf(target, name)!.ID;
            var adjusted = utility.Utility switch
            {
                UtilityKind.Partial => MakeNullable(pc, type),
                UtilityKind.Required => StripNil(pc, type),
                _ => type,
            };
            return new StructType.Field(new NameRef(name, Diagnostics.TextSpan.Empty), GetType(pc, adjusted));
        });
        var evaluated = GetType(pc, pc.Types.StructOf(fields.ToList()));
        pc.Types.NoteSharedShape(evaluated, target);
        return evaluated;
    }

    private Type EvaluateIndexedAccess(PassContext pc, IndexedAccessType indexed)
    {
        var target = Evaluate(pc, indexed.Target);
        var index = Evaluate(pc, indexed.Index);

        var keys = LiteralKeys(index);
        if (keys == null)
        {
            if (ContainsTypeParameter(index)) return indexed;
            return target switch
            {
                TableMapType map => map.ValueType,
                TableArrayType list when IsTypeAssignable(pc, pc.Types.PrimNumber.ID, index.ID) => list.ElementType,
                _ => indexed,
            };
        }

        var shape = FieldsOfBound(pc, target);
        var fields = keys.Select(key => Type.FieldTypeOf(shape, key)).ToList();
        if (fields.Any(field => field == null)) return pc.Types.PrimAny;

        var distinct = fields.DistinctBy(field => field!.ID).Select(field => field!).ToList();
        return distinct.Count == 1 ? distinct[0] : GetType(pc, pc.Types.UnionOf(distinct));
    }

    /// <summary>The type <paramref name="target"/> has its known fields from: for a type parameter such as <c>T extends User</c> its bound.</summary>
    private Type FieldsOfBound(PassContext pc, Type target) =>
        target is TypeParameterType { ExtendsBound: { } bound } ? FieldsOfBound(pc, Evaluate(pc, GetType(pc, bound))) : target;

    /// <summary>The field names a string literal type or a union of them stands for; <c>null</c> for any other type.</summary>
    private static List<string>? LiteralKeys(Type index)
    {
        if (index is LiteralType { Value.StringValue: { } key }) return [key];
        if (index is not UnionType union) return null;

        var keys = union.Types.Select(member => member is LiteralType { Value.StringValue: { } name } ? name : null).ToList();
        return keys.All(key => key != null) ? keys.Select(key => key!).ToList() : null;
    }

    /// <summary>
    /// The type a value of <paramref name="type"/> is used as: the evaluated type, and for a field
    /// <c>Events[K]</c> with <c>K extends keyof Events</c> the union of the types of every field
    /// <c>K</c> may name.
    /// </summary>
    private TypID ApparentType(PassContext pc, TypID type)
    {
        var evaluated = Evaluate(pc, type);
        if (!pc.Pkg!.Types.GetByID(evaluated, out var resolved)) return evaluated;

        return resolved switch
        {
            IndexedAccessType { Index: TypeParameterType { ExtendsBound: { } bound } } indexed
                when pc.Pkg.Types.GetByID(bound, out var boundType) =>
                Evaluate(pc, pc.Pkg.Types.DeclareType(new IndexedAccessType(indexed.Target, boundType)).ID),
            KeyOfType => pc.Types.PrimString.ID,
            _ => evaluated,
        };
    }

    /// <summary>
    /// The base type of a literal type, or of a union of literals of one base type such as
    /// <c>"a" | "b"</c>, whose members are those of the base type; <c>null</c> for any other type.
    /// </summary>
    private static Type? LiteralBase(Type type)
    {
        if (type is LiteralType literal) return literal.BaseType;
        if (type is not UnionType union || !union.Types.All(member => member is LiteralType)) return null;

        var bases = union.Types.Select(member => ((LiteralType)member).BaseType).DistinctBy(baseType => baseType.ID).ToList();
        return bases.Count == 1 ? bases[0] : null;
    }

    /// <summary><paramref name="type"/>, or the base type of the literals it is made of.</summary>
    private TypID WithoutLiterals(PassContext pc, TypID type) =>
        pc.Pkg!.Types.GetByID(type, out var resolved) && LiteralBase(resolved) is { } literalBase ? literalBase.ID : type;

    /// <summary>
    /// Assignability to or from an indexed access that cannot be worked out yet, such as
    /// <c>Events[K]</c> inside the generic body declaring <c>K</c>: it stands for the type of any
    /// field <c>K</c> may name, and for anything where not even that is known. <c>null</c> where
    /// neither side is one.
    /// </summary>
    private bool? UnevaluatedAccessFits(PassContext pc, TypID dst, TypID src)
    {
        if (pc.Pkg!.Types.GetByID(dst, out var destination) && pc.Pkg.Types.GetByID(src, out var accessed)
            && SameKeyAccessFits(pc, destination, accessed) is { } keyFits)
            return keyFits;

        if (destination is IndexedAccessType)
        {
            var apparent = ApparentType(pc, dst);
            return apparent == dst || IsTypeAssignable(pc, apparent, src);
        }

        if (pc.Pkg.Types.GetByID(src, out var source) && source is IndexedAccessType)
        {
            var apparent = ApparentType(pc, src);
            return apparent == src || IsTypeAssignable(pc, dst, apparent);
        }

        return null;
    }

    /// <summary>
    /// Assignability of <c>B[K]</c> to <c>A[K]</c> for the same type parameter <c>K</c> bounded by
    /// literal keys: the field of each key <c>K</c> may be fits the field of the same key, which
    /// keeps the key and the field together where a comparison of every field type would not.
    /// </summary>
    private bool? SameKeyAccessFits(PassContext pc, Type destination, Type source)
    {
        if (destination is not IndexedAccessType { Index: TypeParameterType { ExtendsBound: { } bound } key } target) return null;
        if (source is not IndexedAccessType accessed || accessed.Index.ID != key.ID) return null;
        if (LiteralKeys(GetType(pc, Evaluate(pc, bound))) is not { } keys) return null;

        return keys.All(name =>
        {
            var literal = pc.Types.LiteralOf(LiteralValue.Of(name));
            var targetField = Evaluate(pc, pc.Pkg!.Types.DeclareType(new IndexedAccessType(target.Target, literal)));
            var sourceField = Evaluate(pc, pc.Pkg.Types.DeclareType(new IndexedAccessType(accessed.Target, literal)));
            return IsTypeAssignable(pc, targetField.ID, sourceField.ID);
        });
    }

    /// <summary>
    /// <paramref name="method"/> with its own type parameters replaced by those of
    /// <paramref name="declared"/> at the same position, so a generic method is compared with
    /// the generic signature it implements as one signature, not two unrelated ones.
    /// </summary>
    private FunctionType WithTypeParametersOf(PassContext pc, FunctionType method, FunctionType declared)
    {
        var bindings = method.TypeParams.Zip(declared.TypeParams).ToDictionary(pair => pair.First.ID, Type (pair) => pair.Second);
        return bindings.Count == 0 ? method : (FunctionType)pc.Pkg!.Types.Substitute(method, bindings);
    }

    private static IEnumerable<TypeParameterType> TypeParametersIn(Type type)
    {
        IEnumerable<Type> parts = type switch
        {
            TypeParameterType typeParameter => [],
            FunctionType function => function.ParamTypes.Append(function.VarargType).Append(function.ReturnType).OfType<Type>(),
            UnionType union => union.Types,
            TableArrayType list => [list.ElementType],
            TableMapType map => [map.KeyType, map.ValueType],
            TupleType tuple => tuple.Fields.Select(field => field.Type),
            StructType structure => structure.Fields.Select(field => field.Type).Concat(structure.ElementType == null ? [] : [structure.ElementType]),
            VariadicType variadic => [variadic.ElementType],
            SupertypeOf wildcard => [wildcard.Bound],
            ClassType classType => classType.TypeArguments,
            InterfaceType interfaceType => interfaceType.TypeArguments,
            KeyOfType keyOf => [keyOf.Target],
            IndexedAccessType indexed => [indexed.Target, indexed.Index],
            UtilityType utility => utility.Keys == null ? [utility.Target] : [utility.Target, utility.Keys],
            _ => [],
        };

        var found = type is TypeParameterType self ? [self] : parts.SelectMany(TypeParametersIn);
        return found.DistinctBy(typeParameter => typeParameter.ID);
    }

    /// <summary>
    /// The type an argument is reported against, worked out as far as it is known: for a type
    /// parameter bounded by literal types or <c>keyof</c>, such as <c>K extends keyof Events</c>,
    /// the keys it takes rather than its name.
    /// </summary>
    private TypID ExpectedForMessage(PassContext pc, TypID expected)
    {
        if (!pc.Pkg!.Types.GetByID(expected, out var type)) return expected;
        if (type is UtilityType) return expected;
        if (type is not TypeParameterType { ExtendsBound: { } bound }) return Evaluate(pc, expected);
        return WantsLiteral(pc, bound) ? Evaluate(pc, bound) : expected;
    }

    /// <summary>
    /// Whether a literal written where a value of <paramref name="expected"/> is wanted keeps its
    /// literal type: the expected type is a literal type, a union holding one, <c>keyof</c>, or a
    /// type parameter bounded by one of those.
    /// </summary>
    private bool WantsLiteral(PassContext pc, TypID expected)
    {
        if (!pc.Pkg!.Types.GetByID(expected, out var type)) return false;

        return type switch
        {
            LiteralType or KeyOfType => true,
            UnionType union => union.Types.Any(member => WantsLiteral(pc, member.ID)),
            TypeParameterType { ExtendsBound: { } bound } => WantsLiteral(pc, bound),
            IndexedAccessType when Evaluate(pc, type) is var evaluated && evaluated != type => WantsLiteral(pc, evaluated.ID),
            _ => false,
        };
    }

    /// <summary>
    /// The type of the literal <paramref name="value"/>: its literal type where the type it is
    /// written for wants one, and <paramref name="baseType"/> everywhere else.
    /// </summary>
    private TypID LiteralTypeOf(PassContext pc, Expr value, Type baseType)
    {
        var expected = ExpectedTypeOf(value);
        return expected != TypID.Invalid && LiteralValue.Of(value) is { } literal && WantsLiteral(pc, expected) ? pc.Types.LiteralOf(literal).ID : baseType.ID;
    }

    /// <summary>
    /// <paramref name="fnType"/> with the parameters whose type depends on a type parameter
    /// through <c>keyof</c> or an indexed access, such as <c>callback: Events[K]</c>, filled in
    /// from the arguments, so each argument is checked against the field its key names. A type
    /// parameter bounded by <c>keyof T</c> takes the names of the fields of what <c>T</c> stands for.
    /// </summary>
    private FunctionType WithDependentParameters(PassContext pc, FunctionType fnType, CallArguments arguments)
    {
        if (!fnType.ParamTypes.Append(fnType.VarargType).OfType<Type>().Any(type => IsDependent(type) || DependentBound(pc, type) != null)) return fnType;

        var bindings = BindingsOf(pc, fnType, arguments, position => position < fnType.ParamTypes.Count && !IsDependent(fnType.ParamTypes[position]));
        if (bindings.Count == 0) return fnType;

        return (FunctionType)pc.Pkg!.Types.DeclareType(fnType.With(fnType.ParamTypes.Select(FilledIn), fnType.ParamNames, fnType.ReturnType,
            fnType.VarargType == null ? null : FilledIn(fnType.VarargType), fnType.DefaultParams, fnType.Predicate));

        Type FilledIn(Type parameter) => (DependentBound(pc, parameter) ?? (IsDependent(parameter) ? parameter : null)) is { } dependent
            ? Evaluate(pc, pc.Pkg!.Types.Substitute(dependent, bindings))
            : parameter;
    }

    /// <summary>The bound of a type parameter where it depends on another one, as in <c>K extends keyof T</c>.</summary>
    private Type? DependentBound(PassContext pc, Type type) =>
        type is TypeParameterType { ExtendsBound: { } bound } && GetType(pc, bound) is var bounded && IsDependent(bounded) ? bounded : null;

    private static bool IsDependent(Type type)
    {
        return type switch
        {
            KeyOfType or IndexedAccessType or UtilityType => ContainsTypeParameter(type),
            UnionType union => union.Types.Any(IsDependent),
            FunctionType function => function.ParamTypes.Any(IsDependent) || IsDependent(function.ReturnType),
            _ => false,
        };
    }

    /// <summary>What helps with a key of a table type that names no field at all.</summary>
    private const string NoFieldsHelp = "it has no fields; a table that gets them later needs a type, such as 'local value: { name: string? } = {}'";

    /// <summary>
    /// The type of <c>value["name"]</c> on a struct, class or interface: the type of the field the
    /// literal key names, as <c>events["user:login"]</c> reads a field whose name is no identifier.
    /// <c>null</c> when <paramref name="baseType"/> has no fields or the key is no literal.
    /// </summary>
    private TypID? FieldByKey(PassContext pc, IndexAccessExpr idx, Type baseType, TypID indexType)
    {
        if (Type.FieldNamesOf(baseType) is not { } names) return null;

        if (pc.Pkg!.Types.GetByID(indexType, out var index) && index is TypeParameterType { ExtendsBound: not null })
            return pc.Pkg.Types.DeclareType(new IndexedAccessType(baseType, index)).ID;

        if (KeysOf(pc, idx, indexType) is not { } keys) return null;

        var missing = keys.FirstOrDefault(key => !names.Contains(key));
        if (missing != null)
        {
            if (baseType is StructType table && (MetaEntryOf(pc, table, pc.Types.LiteralOf(LiteralValue.Of(missing)).ID, idx.Index.Span, ReferenceEquals(idx, _assignmentTarget))
                    ?? FieldBehindIndex(pc, table)) is { } inherited)
                return inherited;

            pc.Diag.ReportWithHelp(idx.Index.Span, DiagnosticCode.ErrNoSuchKey, names.Count == 0 ? NoFieldsHelp : null, null, TypeName(pc, baseType.ID), LiteralValue.Of(missing).Text,
                string.Join(", ", names.Select(name => LiteralValue.Of(name).Text)));
            return pc.Types.PrimAny.ID;
        }

        var keyType = keys.Count == 1
            ? pc.Types.LiteralOf(LiteralValue.Of(keys[0]))
            : GetType(pc, pc.Types.UnionOf(keys.Select(key => (Type)pc.Types.LiteralOf(LiteralValue.Of(key)))));
        return Evaluate(pc, pc.Pkg.Types.DeclareType(new IndexedAccessType(baseType, keyType)).ID);
    }

    /// <summary>The names <paramref name="access"/> may read by a key of type <paramref name="key"/>, as far as they are known; <c>null</c> otherwise.</summary>
    private List<string>? KeysOf(PassContext pc, IndexAccessExpr access, TypID key) =>
        access.Index is StringLiteralExpr literal ? [literal.Value] : LiteralKeys(GetType(pc, Evaluate(pc, key)));

    /// <summary>
    /// Assignability involving literal types: a literal fits the same literal and whatever its
    /// base type fits, and only a literal fits a literal type. <c>null</c> where neither side is
    /// a literal, or a union is involved, which is checked member by member.
    /// </summary>
    private bool? LiteralAssignable(PassContext pc, Type destination, Type source)
    {
        if (destination is UnionType || source is UnionType) return null;
        if (destination is KeyOfType { Target: TypeParameterType } keyOf && source is LiteralType { Value.StringValue: { } key })
            return Type.PublicFieldNamesOf(FieldsOfBound(pc, keyOf.Target))?.Contains(key) == true;
        if (source is KeyOfType && destination is not KeyOfType) return IsTypeAssignable(pc, destination.ID, pc.Types.PrimString.ID);
        if (source is LiteralType sourceLiteral)
            return destination is LiteralType ? destination.ID == source.ID : IsTypeAssignable(pc, destination.ID, sourceLiteral.BaseType.ID);
        if (destination is LiteralType) return false;
        return null;
    }
}
