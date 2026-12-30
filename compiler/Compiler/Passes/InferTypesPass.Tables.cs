using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>An entry of a table literal with the types of its key and its value.</summary>
    private readonly record struct TableEntry(TableField Field, TypID Key, TypID Value);

    private static bool IsEmptyTable(Expr value) => value is TableConstructorExpr { Fields.Count: 0 };

    /// <summary>The name a field of a table literal gives, written as a name or as a string key.</summary>
    private static string? TableFieldName(TableField field) => field.Name?.Name ?? (field.Key as StringLiteralExpr)?.Value;

    /// <summary>
    /// The type of a table literal. Written for a list, a map or a type with fields, its values are
    /// typed for what that type holds, and a literal fitting a list or a map is one of that very
    /// type. An empty one without such a type may become anything, so it is a <c>table</c>.
    /// </summary>
    private TypID InferTableConstructor(PassContext pc, TableConstructorExpr table)
    {
        var shape = ShapeFor(pc, table, ExpectedTypeOf(table));
        if (table.Fields.Count == 0)
        {
            if (shape == null) return pc.Types.MapOf(pc.Types.PrimAny, pc.Types.PrimAny);
            return TakesEmptyTable(pc, shape) ? shape.ID : pc.Types.StructOf([]);
        }

        switch (shape)
        {
            case TableArrayType list:
                return InferEntries(pc, table, pc.Types.PrimNumber.ID, list.ElementType.ID, list);
            case TableMapType map:
                return InferEntries(pc, table, map.KeyType.ID, map.ValueType.ID, map);
            case not null when table.Fields.All(field => TableFieldName(field) != null)
                || shape is not InterfaceType { IsContract: true } && table.Fields.Exists(field => TableFieldName(field) != null):
                return InferFields(pc, table, shape);
            default:
                return InferEntries(pc, table, TypID.Invalid, TypID.Invalid, null);
        }
    }

    /// <summary>
    /// The part of <paramref name="expected"/> a table literal is written for: a list, a map, or a
    /// struct, class or interface with fields. Of several in a union it is the one the fields of the
    /// literal fit, such as the member with the same <c>kind = "circle"</c>. <c>null</c> without one.
    /// </summary>
    private Type? ShapeFor(PassContext pc, TableConstructorExpr table, TypID expected)
    {
        if (expected == TypID.Invalid || !pc.Pkg!.Types.GetByID(Evaluate(pc, expected), out var type)) return null;
        if (type is TypeParameterType { ExtendsBound: { } bound }) return ShapeFor(pc, table, bound);
        if (type is not UnionType union) return IsTableShape(type) ? type : null;

        var shapes = union.Types.Select(member => Evaluate(pc, member)).Where(IsTableShape).ToList();
        if (shapes.Count <= 1) return shapes.FirstOrDefault();
        return shapes.FirstOrDefault(shape => CouldBuild(pc, table, shape)) ?? shapes.FirstOrDefault(shape => HasLiteralsOf(pc, table, shape));
    }

    private static bool IsTableShape(Type type) => type is TableArrayType or TableMapType { IsTable: false } || Type.FieldNamesOf(type) != null;

    /// <summary>
    /// Whether the fields of <paramref name="table"/> written as literals fit the literal types
    /// <paramref name="shape"/> declares for them, and there is one at least: the <c>kind</c> that
    /// tells which member of a union a table with a mistake elsewhere is meant to be.
    /// </summary>
    private bool HasLiteralsOf(PassContext pc, TableConstructorExpr table, Type shape)
    {
        var tags = table.Fields
            .Where(field => TableFieldName(field) != null && LiteralValue.Of(field.Value) != null)
            .Select(field => (field.Value, Expected: Type.FieldTypeOf(shape, TableFieldName(field)!)))
            .Where(tag => tag.Expected is LiteralType)
            .ToList();
        return tags.Count > 0 && tags.All(tag => CouldFit(pc, tag.Value, tag.Expected!.ID));
    }

    /// <summary>
    /// Whether an empty table literal is a value of <paramref name="type"/>: a list, a map, or a
    /// type whose fields may all be left out.
    /// </summary>
    private bool TakesEmptyTable(PassContext pc, Type type) => type switch
    {
        TableArrayType or TableMapType => true,
        StructType structure => structure.Fields.All(field => field.IsMeta || IsNullable(pc, field.Type.ID)),
        InterfaceType contract => Type.BaseInterfacesOf(contract).Prepend(contract)
            .All(member => member.Methods.Count == 0 && member.Fields.Values.All(field => IsNullable(pc, field.Type.ID))),
        _ => false,
    };

    /// <summary>Whether <paramref name="table"/> can be written where a value of <paramref name="type"/> is wanted, see <see cref="CouldFit"/>.</summary>
    private bool CouldBuild(PassContext pc, TableConstructorExpr table, Type type)
    {
        if (table.Fields.Count == 0) return TakesEmptyTable(pc, type);

        switch (type)
        {
            case TableArrayType list:
                return table.Fields.All(field => field.Name == null && (field.Key == null || CouldFit(pc, field.Key, pc.Types.PrimNumber.ID))
                    && CouldFit(pc, field.Value, list.ElementType.ID));
            case TableMapType map:
                return table.Fields.All(field => KeyCouldFit(pc, field, map.KeyType) && CouldFit(pc, field.Value, map.ValueType.ID));
            case StructType structure:
                return FieldsCouldFit(pc, table, structure.Fields.Where(field => !field.IsMeta).Select(field => (field.Name.Name, field.Type)), false);
            case InterfaceType contract:
            {
                var members = Type.BaseInterfacesOf(contract).Prepend(contract).ToList();
                var fields = members.SelectMany(member => member.Fields.Select(field => (field.Key, field.Value.Type)));
                var methods = members.SelectMany(member => member.Methods.Keys.Select(name => (name, pc.Types.PrimFunction)));
                return FieldsCouldFit(pc, table, fields.Concat(methods), contract.IsContract);
            }
            default:
                return false;
        }
    }

    private bool KeyCouldFit(PassContext pc, TableField field, Type keyType)
    {
        if (field.Key != null) return CouldFit(pc, field.Key, keyType.ID);
        return IsTypeAssignable(pc, keyType.ID, field.Name != null ? pc.Types.LiteralOf(LiteralValue.Of(field.Name.Name)).ID : pc.Types.PrimNumber.ID);
    }

    private bool FieldsCouldFit(PassContext pc, TableConstructorExpr table, IEnumerable<(string Name, Type Type)> expected, bool isClosed)
    {
        var written = new Dictionary<string, Expr>();
        foreach (var field in table.Fields)
        {
            if (TableFieldName(field) is { } name) written[name] = field.Value;
            else if (isClosed) return false;
        }

        if (written.Count == 0) return false;

        var declared = expected.DistinctBy(field => field.Name).ToList();
        if (isClosed && written.Keys.Any(name => declared.All(field => field.Name != name))) return false;
        return declared.All(field => written.TryGetValue(field.Name, out var value) ? CouldFit(pc, value, field.Type.ID) : TakesNil(pc, field.Type.ID));
    }

    /// <summary>
    /// Types a table literal written for the fields of <paramref name="shape"/>: its string keys name
    /// fields as well, and each value is typed for the field it fills. What it holds under other keys fills none of them.
    /// </summary>
    private TypID InferFields(PassContext pc, TableConstructorExpr table, Type shape)
    {
        var fields = new List<StructType.Field>();
        foreach (var field in table.Fields)
        {
            if (field.Key != null) SynthesizeExpr(pc, field.Key);
            if (TableFieldName(field) is not { } key)
            {
                SynthesizeExpr(pc, field.Value);
                continue;
            }

            var name = field.Name ?? new NameRef(key, field.Key!.Span);
            var type = SynthesizeFor(pc, field.Value, MemberExpected(pc, shape, name.Name)?.ID ?? TypID.Invalid);
            fields.Add(new StructType.Field(name, GetType(pc, FirstValue(pc, type))));
        }

        table.WrittenFor = shape;
        CheckContractLiteral(pc, table, shape);
        return pc.Types.StructOf(fields);
    }

    /// <summary>
    /// The type a table literal gives the member <paramref name="name"/> of <paramref name="shape"/>:
    /// that of the field, or the signature of the method, which is called with the table itself first.
    /// </summary>
    private Type? MemberExpected(PassContext pc, Type shape, string name)
    {
        if (Type.FieldTypeOf(shape, name) is { } field) return field;
        if (shape is not InterfaceType contract || MethodOf(contract, name) is not FunctionType method) return null;
        return DeclaresInstanceMethod(contract, name) && !StartsWithSelfParam(method) ? WithSelfParam(pc, contract, method) : method;
    }

    /// <summary>
    /// Types a table literal entry by entry, for keys of type <paramref name="key"/> and values of
    /// type <paramref name="value"/> where a list or map is wanted. It is of the type
    /// <paramref name="shape"/> when every entry fits, and of all it holds itself otherwise, so the
    /// entry that does not fit is found. A list of unknown values such as <c>{ ... }</c> is any table,
    /// as nothing is known about what is done with it.
    /// </summary>
    private TypID InferEntries(PassContext pc, TableConstructorExpr table, TypID key, TypID value, Type? shape)
    {
        var entries = new List<TableEntry>();
        var takesUnknownValues = false;
        foreach (var field in table.Fields)
        {
            var keyType = field.Key != null ? FirstValue(pc, SynthesizeFor(pc, field.Key, key))
                : field.Name == null ? pc.Types.PrimNumber.ID
                : WantsLiteral(pc, key) ? pc.Types.LiteralOf(LiteralValue.Of(field.Name.Name)).ID
                : pc.Types.PrimString.ID;
            var type = SynthesizeFor(pc, field.Value, value);
            if (field.Kind != TableFieldKind.Positional || field != table.Fields[^1])
            {
                entries.Add(new TableEntry(field, keyType, FirstValue(pc, type)));
                continue;
            }

            var (values, rest) = ValuesOf(pc, field.Value, type);
            if (rest is { } further) values.Add(further);
            takesUnknownValues = rest == pc.Types.PrimAny.ID;
            entries.AddRange(values.Select(each => new TableEntry(field, keyType, each)));
        }

        var isWrittenFor = shape != null && !ContainsTypeParameter(shape);
        if (isWrittenFor && entries.All(entry => IsTypeAssignable(pc, key, entry.Key) && IsTypeAssignable(pc, value, entry.Value))) return shape!.ID;

        if (takesUnknownValues) return pc.Types.MapOf(pc.Types.PrimAny, pc.Types.PrimAny);
        if (table.Fields.All(field => field.Kind == TableFieldKind.Positional))
            return pc.Types.ArrayOf(GetType(pc, TypeOfAll(entries.Select(entry => entry.Value))));
        if (table.Fields.All(field => field.Kind == TableFieldKind.Named))
            return pc.Types.StructOf(entries.Select(entry => new StructType.Field(entry.Field.Name!, GetType(pc, TypeStartingWith(pc, entry.Field.Value, entry.Value)))));

        return pc.Types.MapOf(GetType(pc, TypeOfAll(entries.Select(entry => entry.Key))), GetType(pc, TypeOfAll(entries.Select(entry => entry.Value))));

        TypID TypeOfAll(IEnumerable<TypID> types) => isWrittenFor ? JoinTypes(pc, types.Select(type => GetType(pc, type))) : CommonType(pc, types);
    }

    /// <summary>The keys and values of <paramref name="table"/>, each with the type <paramref name="shape"/> wants there.</summary>
    private IEnumerable<(Expr Part, TypID Expected, string? Note)> PartsOf(PassContext pc, TableConstructorExpr table, Type shape)
    {
        foreach (var field in table.Fields)
        {
            var keyType = shape switch
            {
                TableArrayType => pc.Types.PrimNumber,
                TableMapType map => map.KeyType,
                _ => null,
            };
            if (field.Key != null && keyType != null) yield return (field.Key, keyType.ID, null);

            var valueType = shape switch
            {
                TableArrayType list => list.ElementType,
                TableMapType map => map.ValueType,
                _ => TableFieldName(field) is { } name ? MemberExpected(pc, shape, name) : null,
            };
            if (valueType != null) yield return (field.Value, valueType.ID, TableFieldName(field) is { } label ? $"'{label}' is a field of '{TypeName(pc, shape.ID)}'" : null);
        }
    }

    /// <summary>The widest of <paramref name="types"/>, or <c>any</c> when they have nothing in common or one of them is unknown.</summary>
    private TypID CommonType(PassContext pc, IEnumerable<TypID> types)
    {
        TypID? common = null;
        var holdsNil = false;
        foreach (var type in types)
        {
            if (type == pc.Types.PrimAny.ID) return type;
            if (type == pc.Types.PrimNil.ID)
                holdsNil = true;
            else
                common = common == null ? type : WiderType(pc, common.Value, type) ?? pc.Types.PrimAny.ID;
        }

        if (common == null) return holdsNil ? pc.Types.PrimNil.ID : pc.Types.PrimAny.ID;
        return holdsNil && common != pc.Types.PrimAny.ID ? MakeNullable(pc, common.Value) : common.Value;
    }
}
