using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// The type of a call to a function of the standard library whose results depend on its
    /// arguments in a way its declaration cannot say, such as the element <c>table.remove(list)</c>
    /// returns. <paramref name="declared"/>, what the declaration says, for every other call.
    /// </summary>
    private TypID LibraryResult(PassContext pc, FunctionCallExpr call, TypID declared)
    {
        if (call.Arguments.Count == 0 || LibraryNameOf(pc.Pkg!, call.Callee) is not { } name) return declared;

        return name switch
        {
            "assert" => AssertedValues(pc, call),
            "select" => SelectedValues(pc, call),
            "next" when EntryTypes(pc, call.Arguments[0]) is var (key, value) =>
                pc.Types.DeclareType(new TupleType([new TupleType.Field(null, GetType(pc, MakeNullable(pc, key))), new TupleType.Field(null, GetType(pc, MakeNullable(pc, value)))])).ID,
            "unpack" or "table.unpack" when ElementType(pc, call.Arguments[0]) is { } element => pc.Types.DeclareType(new VariadicType(element)).ID,
            "table.pack" => pc.Types.StructOf([new StructType.Field(new NameRef("n", Diagnostics.TextSpan.Empty), pc.Types.PrimNumber)], pc.Types.PrimAny),
            "table.remove" when ElementType(pc, call.Arguments[0]) is { } element => element.ID,
            "string.match" or "string.gmatch" when call.Arguments.Count > 1 && CapturesPosition(call.Arguments[1]) => pc.Types.PrimAny.ID,
            _ => declared,
        };
    }

    /// <summary>
    /// The signature a call of a library function is checked against where its parameters depend on each
    /// other in a way its declaration cannot say: <c>table.insert(list, value)</c> takes what the list
    /// holds. Only for a list whose type is written, as one without a type may get any value.
    /// </summary>
    private FunctionType LibrarySignature(PassContext pc, FunctionCallExpr call, FunctionType declared)
    {
        if (call.Arguments is not [var list, .., var value] || call.Arguments.Count > declared.ParamTypes.Count || IsMultiReturnExpr(value)) return declared;
        if (LibraryNameOf(pc.Pkg!, call.Callee) != "table.insert" || ElementType(pc, list) is not { } element || !HasWrittenType(pc, GetAccessPath(list))) return declared;

        var position = call.Arguments.Count - 1;
        var parameters = declared.ParamTypes.Take(position).Append(element);
        return (FunctionType)pc.Types.DeclareType(declared.With(parameters, declared.ParamNames.Take(position + 1), declared.ReturnType, null, [], null));
    }

    /// <summary>Whether <paramref name="place"/> is declared with a type: an annotated variable or a member of a class or interface.</summary>
    private bool HasWrittenType(PassContext pc, AccessPath? place) => (place == null ? null : AssignmentsOf(pc)?.Resolve(place)) switch
    {
        SymPath variable => AssignmentsOf(pc)!.IsAnnotated(variable.Sym),
        FieldPath field => GetType(pc, StripNil(pc, ResolveAccessPathType(pc, field.Base))) is ClassType or ClassTableType or InterfaceType || HasWrittenType(pc, field.Base),
        IndexPath entry => HasWrittenType(pc, entry.Base),
        _ => false,
    };

    /// <summary>
    /// The name of the global of the standard library <paramref name="callee"/> refers to, with the
    /// table it is in; <c>null</c> for a function of the program itself.
    /// </summary>
    private static string? LibraryNameOf(PackageContext package, Expr callee) => callee switch
    {
        NameExpr name when package.Syms.GetByID(name.Name.Sym, out var symbol) && symbol.Flags.HasFlag(SymbolFlags.External) => name.Name.Name,
        DotAccessExpr { Object: NameExpr } member when LibraryNameOf(package, member.Object) is { } library => $"{library}.{member.FieldName.Name}",
        _ => null,
    };

    private bool IsLibraryFunction(PassContext pc, Expr expression) => LibraryNameOf(pc.Pkg!, Unparen(expression)) != null && GetType(pc, expression.Type) is FunctionType;

    /// <summary>What <c>assert(value, ...)</c> returns: its arguments, the first of them neither nil nor false.</summary>
    private TypID AssertedValues(PassContext pc, FunctionCallExpr call)
    {
        var (values, further) = PassedValues(pc, call, 0);
        if (values.Count == 0) return further ?? pc.Types.PrimAny.ID;

        values[0] = Split(pc, values[0], Truthiness(pc)).Passing ?? pc.Types.PrimNever.ID;
        return SeveralValues(pc, values, further);
    }

    /// <summary>
    /// What <c>select(n, ...)</c> returns: the number of values for <c>"#"</c>, the ones from
    /// <c>n</c> on when it is written as a number, otherwise some of them.
    /// </summary>
    private TypID SelectedValues(PassContext pc, FunctionCallExpr call)
    {
        if (call.Arguments[0] is StringLiteralExpr { Value: "#" }) return pc.Types.PrimNumber.ID;

        var (values, further) = PassedValues(pc, call, 1);
        if (call.Arguments[0] is NumberLiteralExpr { Kind: NumberKind.Int } literal && int.TryParse(literal.Raw, out var position) && position > 0)
        {
            var selected = values.Skip(position - 1).ToList();
            return selected.Count > 0 ? SeveralValues(pc, selected, further) : further ?? pc.Types.PrimAny.ID;
        }

        var types = (further is { } rest ? values.Append(rest) : values).ToList();
        return types.Count == 0 ? pc.Types.PrimAny.ID : pc.Types.DeclareType(new VariadicType(GetType(pc, CommonType(pc, types)))).ID;
    }

    /// <summary>The types of the values passed to <paramref name="call"/> after the first <paramref name="skipped"/> arguments.</summary>
    private (List<TypID> Values, TypID? Further) PassedValues(PassContext pc, FunctionCallExpr call, int skipped)
    {
        if (call.Arguments.Count <= skipped) return ([], null);

        var single = call.Arguments.Skip(skipped).SkipLast(1).Select(argument => FirstValue(pc, argument.Type));
        var (last, further) = ValuesOf(pc, call.Arguments[^1], call.Arguments[^1].Type);
        return (single.Concat(last).ToList(), further);
    }

    private TypID SeveralValues(PassContext pc, List<TypID> values, TypID? further)
    {
        if (values.Count == 1 && (further == null || further == values[0])) return values[0];

        var fields = values.Select(value => new TupleType.Field(null, GetType(pc, value))).ToList();
        if (further is { } rest) fields.Add(new TupleType.Field(null, pc.Types.DeclareType(new VariadicType(GetType(pc, rest)))));
        return pc.Types.DeclareType(new TupleType(fields)).ID;
    }

    private (TypID Key, TypID Value)? EntryTypes(PassContext pc, Expr table) => GetType(pc, StripNil(pc, FirstValue(pc, table.Type))) switch
    {
        TableArrayType list => (pc.Types.PrimNumber.ID, list.ElementType.ID),
        TableMapType { IsTable: false } map => (map.KeyType.ID, map.ValueType.ID),
        _ => null,
    };

    private Type? ElementType(PassContext pc, Expr list) =>
        Type.ElementTypeOf(GetType(pc, StripNil(pc, FirstValue(pc, list.Type))));

    /// <summary>Whether <paramref name="pattern"/> has a <c>()</c>, which captures a position, a number, instead of text.</summary>
    private static bool CapturesPosition(Expr pattern) => Unparen(pattern) is StringLiteralExpr literal && literal.Value.Contains("()", StringComparison.Ordinal);

    /// <summary>
    /// What is known after <paramref name="statement"/>: a call of <c>assert</c> only returns when
    /// its first argument holds, so what follows sees it like the body of an <c>if</c>.
    /// </summary>
    private void NoteAssertion(PassContext pc, Expr statement)
    {
        if (statement is FunctionCallExpr { Arguments: [var condition, ..] } call && LibraryNameOf(pc.Pkg!, call.Callee) == "assert")
            _narrowed = AnalyzeCondition(pc, condition).True;
    }
}
