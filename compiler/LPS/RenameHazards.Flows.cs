using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>
/// The part that follows values from one type to another. A table that goes into a value of unknown
/// type may come out of any other, where nothing links its names with those it was written with.
/// </summary>
internal sealed partial class RenameHazards
{
    /// <summary>The functions of Lua that neither keep, pass on nor look into the values of unknown type they take.</summary>
    private static readonly string[] Bystanders =
        ["print", "type", "tostring", "tonumber", "ipairs", "rawequal", "rawlen", "getmetatable", "format", "write", "sort", "concat", "remove"];

    private readonly Dictionary<Type, HashSet<Type>> _bearers = [];

    /// <summary>A value of the type <paramref name="Given"/> that reaches a place of the type <paramref name="Place"/>, as an argument of <paramref name="Callee"/> when it is one.</summary>
    private sealed record Flow(TextSpan Span, Type? Given, Type Place, bool IsUntyped, Expr? Value = null, NameTarget? Callee = null);

    /// <summary>Whether the name is one that code sees which goes through the fields of a value.</summary>
    private bool IsData => _isData || _targets.OfType<PathTarget>().Any();

    /// <summary>
    /// A place where values with a member of the name lose their type or get one again: the member
    /// meant or another of that name, of an object of a class or of a plain table.
    /// </summary>
    private readonly record struct Crossing(TextSpan Span, Type? Place, bool IsMeant, bool IsObject);

    /// <summary>
    /// A table with the name that goes into a value of unknown type while another place takes such a
    /// value for a type that has the name too, or reads the names of one. An object of a class is
    /// never taken for one of another class. What is thrown as an error counts for the types only:
    /// its names are read by those who know its type.
    /// </summary>
    private string? ThroughUnknown()
    {
        var leaving = new List<Crossing>();
        var generic = new List<Crossing>();
        var entering = new List<Crossing>();
        var isForgotten = false;
        TextSpan? kept = null, reading = null;

        foreach (var file in _snapshot.ProjectResults())
        {
            foreach (var node in NodeTree.Index(file.Hir).Values)
            {
                if (node is IndexAccessExpr access && MayNameField(access) && TypeOf(access.Object.Type) is { } receiver && SaysNothing(receiver)) reading ??= access.Span;

                foreach (var flow in FlowsOf(node))
                {
                    var isLeaving = IsLeaving(flow);
                    var crossings = isLeaving || flow.Place.ContainsTypeParameter ? Carried(file, flow).ToList() : [];
                    (isLeaving ? leaving : generic).AddRange(crossings);
                    isForgotten |= isLeaving && flow.Given is { ContainsTypeParameter: true };
                    if (isLeaving && crossings.Any(crossing => crossing.IsMeant) && !IsStandard(flow.Callee, "error")) kept ??= flow.Span;
                    if (flow is { IsUntyped: true, Callee: { } callee } && ReadsNames(callee)) reading ??= flow.Span;
                    entering.AddRange(EnteredBy(flow).SelectMany(place => Crossings(flow.Span, place)));
                }
            }
        }

        if (isForgotten)
        {
            leaving.AddRange(generic);
            kept ??= generic.Where(crossing => crossing.IsMeant).Select(crossing => crossing.Span).FirstOrDefault();
        }

        foreach (var from in leaving)
        {
            var to = entering.FirstOrDefault(crossing => crossing.IsMeant != from.IsMeant && !(crossing.IsObject && from.IsObject));
            if (to.Place == null) continue;

            return $"{_snapshot.Describe(from.Span)} puts a table with '{_name}' into a value of unknown type, and {_snapshot.Describe(to.Span)} takes one for '{Show(to.Place)}', which has the name too. Give that value a type first";
        }

        return kept != null && reading != null && IsData
            ? $"{_snapshot.Describe(kept)} puts a table with '{_name}' into a value of unknown type, and {_snapshot.Describe(reading)} reads the names in one. Give that value a type first"
            : null;
    }

    /// <summary>The members of the name that come along with the value.</summary>
    private IEnumerable<Crossing> Carried(AnalysisResult file, Flow flow)
    {
        var known = flow.Given == null ? [] : Crossings(flow.Span, flow.Given is FunctionType function ? function.ReturnType : flow.Given);
        return flow.Value != null && IsTableAround(file, flow.Value) ? known.Append(new Crossing(flow.Span, null, IsMeant: true, IsObject: false)) : known;
    }

    private IEnumerable<Crossing> Crossings(TextSpan span, Type type)
    {
        return Bearers(type).Select(owner => new Crossing(span, type, _owners.Contains(owner), owner is ClassType)).Distinct();
    }

    /// <summary>Whether a value of a known type becomes one of an unknown type, out of which it may come again.</summary>
    private bool IsLeaving(Flow flow)
    {
        if (!IsUnknown(flow.Place) || IsAroundIt(flow)) return false;
        return !IsStandard(flow.Callee, Bystanders);
    }

    /// <summary>
    /// Whether a list or a map is given to <c>pairs</c>, which reads its keys and hands out what it
    /// holds with the type it has. The names in there stay unread.
    /// </summary>
    private bool IsAroundIt(Flow flow)
    {
        return flow.Given is TableArrayType or TableMapType { IsTable: false } && IsStandard(flow.Callee, "pairs");
    }

    /// <summary>Whether <paramref name="callee"/> is one of the functions of Lua called <paramref name="names"/>.</summary>
    private bool IsStandard(NameTarget? callee, params string[] names)
    {
        return callee is SymbolTarget or MemberTarget
            && _snapshot.Names.DeclarationsOf(callee).Any(declaration => IsStandardLibrary(declaration.Span.File) && names.Contains(declaration.Name));
    }

    /// <summary>The types a value of unknown type is taken for: the place it reaches, or the parameters of a function given to code that passes it anything.</summary>
    private IEnumerable<Type> EnteredBy(Flow flow)
    {
        if (flow.IsUntyped) return [flow.Place];
        if (flow.Given is not FunctionType given) return [];

        return flow.Place is FunctionType expected
            ? given.ParamTypes.Zip(expected.ParamTypes).Where(pair => IsUnknown(pair.Second)).Select(pair => pair.First)
            : IsUnknown(flow.Place) || flow.Place.Kind == TypeKind.PrimitiveFunction ? given.ParamTypes : [];
    }

    /// <summary>Whether the value has the name itself or in something it holds.</summary>
    private bool Carries(AnalysisResult file, Flow flow) => flow.Given != null && Holds(flow.Given) || flow.Value != null && IsTableAround(file, flow.Value);

    private bool IsTableAround(AnalysisResult file, Expr expression) => _targets.OfType<PathTarget>().Any(path => IsTableOf(file, expression, path, isDirect: false));

    /// <summary>Whether <paramref name="expression"/> is the table the field at <paramref name="path"/> is in, or one around it.</summary>
    private bool IsTableOf(AnalysisResult file, Expr expression, PathTarget path, bool isDirect = true)
    {
        if (_snapshot.Names.PathTo(file, expression) is not { } table || table.Root != path.Root || !path.Path.StartsWith(table.Prefix, StringComparison.Ordinal)) return false;
        return !isDirect || !path.Path[table.Prefix.Length..].Contains('.');
    }

    /// <summary>The classes, interfaces and table types in <paramref name="type"/> that have a member of the name.</summary>
    private HashSet<Type> Bearers(Type type)
    {
        if (_bearers.TryGetValue(type, out var known)) return known;

        var bearers = _bearers[type] = [];
        if (type is ClassType or InterfaceType or StructType) bearers.UnionWith(_snapshot.Names.MembersOf(type, _name).OfType<MemberTarget>().Select(member => member.Owner));

        var parts = type switch
        {
            UnionType union => union.Types,
            TableArrayType array => [array.ElementType],
            TableMapType map => [map.ValueType],
            VariadicType variadic => [variadic.ElementType],
            TupleType tuple => tuple.Fields.Select(field => field.Type),
            StructType structType => structType.Fields.Select(field => field.Type),
            InterfaceType interfaceType => Type.BaseInterfacesOf(interfaceType).Prepend(interfaceType).SelectMany(owner => owner.Fields.Values).Select(field => field.Type),
            ClassTableType table => [table.Class],
            ClassType classType => Type.ClassChainOf(classType).SelectMany(owner => owner.InstanceFields.Values).Select(field => field.Type),
            _ => Enumerable.Empty<Type>(),
        };
        foreach (var part in parts.ToList()) bearers.UnionWith(Bearers(part));
        return bearers;
    }

    /// <summary>Whether nothing is known about a value of <paramref name="type"/>, or about what it holds.</summary>
    private static bool IsUnknown(Type? type)
    {
        return type switch
        {
            null => false,
            TableArrayType array => IsUnknown(array.ElementType),
            TableMapType map => IsUnknown(map.ValueType),
            VariadicType variadic => IsUnknown(variadic.ElementType),
            UnionType union => union.Types.Any(IsUnknown),
            _ => type.Kind == TypeKind.PrimitiveAny,
        };
    }

    /// <summary>Whether the key of an access is a text known only at runtime. A number names no field, whatever takes it.</summary>
    private bool MayNameField(IndexAccessExpr access) => access.Index is not StringLiteralExpr && (TypeOf(access.Index.Type) is not { } key || MayBeText(key));

    private static bool MayBeText(Type type)
    {
        return type switch
        {
            LiteralType literal => MayBeText(literal.BaseType),
            EnumType enumType => MayBeText(enumType.BaseType),
            UnionType union => union.Types.Any(MayBeText),
            ClassType or ClassTableType or StructType or TableArrayType or TableMapType or FunctionType => false,
            _ => type.Kind is not (TypeKind.PrimitiveNumber or TypeKind.PrimitiveBool or TypeKind.PrimitiveNil or TypeKind.PrimitiveFunction),
        };
    }

    /// <summary>Every value <paramref name="node"/> itself hands to a place with a type of its own.</summary>
    private IEnumerable<Flow> FlowsOf(Node node)
    {
        var flows = node switch
        {
            LocalDecl local => Given(local.Variables.Select(variable => TypeOf(variable.TypeAnnotation)).ToList(), local.Values),
            AssignStmt assignment => Given(assignment.Targets.Select(target => TypeOf(target.Type)).ToList(), assignment.Values),
            TypeCastExpr cast => Given([TypeOf(cast.TargetType)], [cast.Inner]),
            TypeCheckExpr check => Given([TypeOf(check.TargetType)], [check.Inner]),
            MatchStmt match => match.Arms.SelectMany(arm => Given([TypeOf(arm.Pattern.TypeRef)], [match.Scrutinee])),
            MatchExpr match => match.Arms.SelectMany(arm => Given([TypeOf(arm.Pattern.TypeRef)], [match.Scrutinee])),
            Parameter { DefaultValue: { } value } parameter => Given([TypeOf(parameter.TypeAnnotation)], [value]),
            TableConstructorExpr table => InTable(table),
            NewExpr creation => Passed(creation.Arguments, creation.Called ?? (TypeOf(creation.Type) as ClassType)?.ConstructorType, null, 0),
            FunctionCallExpr call => Passed(call.Arguments, TypeOf(call.Callee.Type) as FunctionType, CalleeOf(call.Callee), 0),
            MethodCallExpr call => PassedToMethod(call),
            ClassDecl declaration => declaration.Fields.Where(field => field.DefaultValue != null).SelectMany(field => Given([TypeOf(field.TypeAnnotation)], [field.DefaultValue!])),
            _ => [],
        };
        return flows.Concat(Returned(node)).Concat(Vouched(node));
    }

    /// <summary>What a function with a return type such as <c>value is Person</c> takes its parameter for.</summary>
    private IEnumerable<Flow> Vouched(Node node)
    {
        foreach (var (returns, _) in FunctionBodies(node))
        {
            if (returns is TypePredicateRef predicate && TypeOf(predicate.TargetType) is { } place) yield return new Flow(predicate.Span, null, place, IsUntyped: true);
        }
    }

    private IEnumerable<Flow> Given(IReadOnlyList<Type?> places, IReadOnlyList<Expr> values)
    {
        for (var position = 0; position < places.Count; position++)
        {
            var value = position < values.Count ? values[position] : values.LastOrDefault();
            if (places[position] is { } place && value != null) yield return new Flow(value.Span, TypeOf(value.Type), place, IsUntyped(value, position - values.Count + 1), value);
        }
    }

    private IEnumerable<Flow> InTable(TableConstructorExpr table)
    {
        if (TypeOf(table.Type) is not { } type) return [];

        var element = type switch
        {
            TableArrayType array => array.ElementType,
            TableMapType map => map.ValueType,
            _ => null,
        };
        return table.Fields.Where(field => field.Value != null)
            .SelectMany(field => Given([field.Name == null ? element : FieldType(type, field.Name.Name) ?? element], [field.Value]));
    }

    private IEnumerable<Flow> Returned(Node node)
    {
        foreach (var (returns, body) in FunctionBodies(node))
        {
            if (TypeOf(returns) is not { } place) continue;

            var places = place is TupleType tuple ? tuple.Fields.Select(field => (Type?)field.Type).ToList() : [place];
            foreach (var flow in body.SelectMany(ReturnsIn).SelectMany(statement => Given(places, statement.Values))) yield return flow;
        }
    }

    private IEnumerable<Flow> PassedToMethod(MethodCallExpr call)
    {
        if (TypeOf(call.Object.Type) is not { } receiver) return [];

        var signature = call.Extension?.Signature ?? MemberResolver.FindMethod(receiver, call.MethodName.Name, _snapshot.Types);
        var offset = signature is { ParamNames: ["self", ..] } ? 1 : 0;
        return Passed(call.Arguments, signature, _snapshot.Names.MembersOf(receiver, call.MethodName.Name).FirstOrDefault(), offset);
    }

    /// <summary>
    /// The arguments of a call. A type parameter takes whatever the call gives it, which is of an
    /// unknown type when another argument is, as in <c>push(list, value)</c> with a list of anything.
    /// A function of unknown type takes everything as one, and <c>table.insert</c> what the list holds.
    /// </summary>
    private IEnumerable<Flow> Passed(List<Expr> arguments, FunctionType? signature, NameTarget? callee, int offset)
    {
        var isMixed = arguments.Any(argument => IsUnknown(TypeOf(argument.Type)));
        var filled = arguments.Count > 0 && IsStandard(callee, "insert") ? TypeOf(arguments[0].Type) as TableArrayType : null;
        for (var position = 0; position < arguments.Count; position++)
        {
            var place = signature == null ? _snapshot.Types.PrimAny
                : position + offset < signature.ParamTypes.Count ? signature.ParamTypes[position + offset]
                : signature.IsVararg ? signature.VarargType ?? _snapshot.Types.PrimAny : null;
            if (place is TypeParameterType && isMixed) place = _snapshot.Types.PrimAny;
            if (filled != null) place = position == 0 ? filled : filled.ElementType;
            if (place != null) yield return new Flow(arguments[position].Span, TypeOf(arguments[position].Type), place, IsUntyped(arguments[position], 0), arguments[position], callee);
        }
    }
}
