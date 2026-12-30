using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>
/// Finds what the types of a program cannot vouch for when a name written in tables or reachable
/// through them changes: places that read it from a value of unknown type, that take a table from
/// outside the program for one with the name, or that treat names as data.
/// </summary>
internal sealed class RenameHazards
{
    private static readonly string[] NameReaders = ["pairs", "next", "rawget", "rawset"];

    private readonly WorkspaceSnapshot _snapshot;
    private readonly OccurrenceIndex _index;
    private readonly HashSet<NameTarget> _targets;
    private readonly HashSet<Type> _owners;
    private readonly Dictionary<Type, bool> _holds = [];
    private readonly Occurrence _renamed;
    private readonly string _name;
    private readonly bool _isData;

    public RenameHazards(WorkspaceSnapshot snapshot, Occurrence renamed)
    {
        _snapshot = snapshot;
        _index = snapshot.Occurrences;
        _targets = _index.TargetsAlike(renamed).ToHashSet();
        _owners = _targets.OfType<MemberTarget>().Select(member => member.Owner).Where(owner => owner is not EnumType).ToHashSet();
        _renamed = renamed;
        _name = renamed.Name;
        _isData = _owners.Any(owner => IsField(owner, _name));
    }

    /// <summary>The first thing that keeps the name from being changed safely, or null when there is none.</summary>
    public string? Find()
    {
        if (_targets.OfType<PathTarget>().FirstOrDefault(path => !IsFollowed(path)) is { } path && !_index.WrittenAlike(_renamed).Any(_index.IsGlobal))
        {
            return $"the type of the value does not say where '{path.Path.Split('.')[^1]}' is declared";
        }

        if (LooseUse() is { } use)
        {
            return $"'{_name}' is also used at {_snapshot.Describe(use)} on a value of unknown type, which may be the same one. Give that value a type first";
        }

        if (NameAsText() is { } text)
        {
            return $"the text \"{_name}\" at {_snapshot.Describe(text)} may be compared with what 'typeof' gives, which is the name of the type";
        }

        if (_owners.Count == 0) return null;
        if (_snapshot.Types.SharedShapes.Any(shape => shape.Place is TableMapType && _owners.Contains(NameResolver.Definition(shape.Value))))
        {
            return $"tables with '{_name}' are also used as a map from strings, where the name is a key";
        }

        if (_snapshot.Types.All.OfType<KeyOfType>().FirstOrDefault(keys => Owns(keys.Target)) is { } named)
        {
            return $"the names of the fields of '{Show(named.Target)}' are used as values with 'keyof'";
        }

        return _snapshot.ProjectResults().Select(FindIn).FirstOrDefault(hazard => hazard != null);
    }

    /// <summary>
    /// A use of the name on a value whose type does not say what it is, unless the value is a table
    /// that was written in place and stays the variable's own.
    /// </summary>
    private TextSpan? LooseUse()
    {
        var isReachable = _owners.Count > 0 || _targets.Any(target => target is PathTarget) || IsExported();
        if (!isReachable) return null;

        return _index.All
            .Where(occurrence => occurrence.Name == _name && occurrence.Written.Role != WrittenRole.TypeKey && HolderOf(occurrence) is not TableMapType)
            .FirstOrDefault(occurrence => occurrence.Targets.Any(target => !_targets.Contains(target) && IsLoose(target)))
            ?.Written.Name.Span;
    }

    /// <summary>The type of the value or table the name is written on.</summary>
    private Type? HolderOf(Occurrence occurrence)
    {
        return occurrence.Written.Owner switch
        {
            DotAccessExpr access => _snapshot.Names.TypeOf(occurrence.File, access.Object),
            MethodCallExpr call => _snapshot.Names.TypeOf(occurrence.File, call.Object),
            IndexAccessExpr access => _snapshot.Names.TypeOf(occurrence.File, access.Object),
            TableConstructorExpr table => TypeOf(table.Type),
            _ => null,
        };
    }

    private bool IsLoose(NameTarget target)
    {
        return target switch
        {
            UnknownMemberTarget => true,
            PathTarget path => !IsOwnTable(path),
            _ => false,
        };
    }

    /// <summary>
    /// A field reached through a variable whose type does not say where the value comes from: it can
    /// only be followed when the variable keeps a table the program writes in place.
    /// </summary>
    private bool IsFollowed(PathTarget path)
    {
        return HoldsOwnTable(path.Root) && (!path.Path.Contains('.')
            || _index.All.Any(occurrence => occurrence.Written.Role == WrittenRole.FunctionPath && occurrence.Targets.Contains(path)));
    }

    private bool IsOwnTable(PathTarget path)
    {
        if (path.Path.Contains('.') || !_snapshot.TryGetSymbol(path.Root, out var root)) return false;
        if (TypeOf(root.Type) is { } type && _snapshot.Names.MembersOf(type, path.Path).Count > 0) return false;
        return HoldsOwnTable(path.Root);
    }

    /// <summary>Whether the variable <paramref name="id"/> starts out as a table written in place and is never given another value.</summary>
    private bool HoldsOwnTable(SymID id)
    {
        if (!_snapshot.TryGetSymbol(id, out var root)) return false;
        if (!_snapshot.TryGetNode(root.DeclaringNode, out var node, out _) || node is not LocalDecl local) return false;

        var position = local.Variables.FindIndex(variable => variable.Name.Name == root.Name);
        if (position < 0 || position >= local.Values.Count || local.Values[position] is not TableConstructorExpr) return false;
        return !Nodes<AssignStmt>().Any(assignment => assignment.Targets.Any(target => target is NameExpr name && _snapshot.Origin(name.Name.Sym) == id));
    }

    /// <summary>A text equal to the name of a renamed class in a program that asks values for their class with <c>typeof</c>.</summary>
    private TextSpan? NameAsText()
    {
        var isClass = _targets.OfType<SymbolTarget>().Any(target => _snapshot.TryGetSymbol(target.Symbol, out var symbol) && symbol.Kind is SymbolKind.Class or SymbolKind.Enum);
        return isClass && Nodes<TypeOfExpr>().Any() ? Nodes<StringLiteralExpr>().FirstOrDefault(text => text.Value == _name)?.Span : null;
    }

    private bool IsExported()
    {
        return _targets.OfType<SymbolTarget>().Any(target => _snapshot.TryGetSymbol(target.Symbol, out var symbol)
            && Nodes<ExportStmt>().Any(export => export.Declaration.ID == symbol.DeclaringNode));
    }

    private string? FindIn(AnalysisResult file)
    {
        foreach (var node in NodeTree.Index(file.Hir).Values)
        {
            var hazard = node switch
            {
                LocalDecl local => FromOutside(local.Variables.Select(variable => TypeOf(variable.TypeAnnotation)).ToList(), local.Values),
                AssignStmt assignment => FromOutside(assignment.Targets.Select(target => TypeOf(target.Type)).ToList(), assignment.Values),
                TypeCastExpr cast => FromOutside([TypeOf(cast.TargetType)], [cast.Inner]),
                TypeCheckExpr check => FromOutside([TypeOf(check.TargetType)], [check.Inner]),
                Parameter { DefaultValue: { } value } parameter => FromOutside([TypeOf(parameter.TypeAnnotation)], [value]),
                TableConstructorExpr table => FieldsFromOutside(table),
                IndexAccessExpr access => ComputedName(access),
                NewExpr creation => InCall(creation.Arguments, ConstructorOf(TypeOf(creation.Type)), null, 0),
                FunctionCallExpr call => InCall(call.Arguments, TypeOf(call.Callee.Type) as FunctionType, CalleeOf(call.Callee), 0),
                MethodCallExpr call => InMethodCall(call),
                _ => null,
            } ?? ReturnedFromOutside(node) ?? FieldDefaults(node);
            if (hazard != null) return hazard;
        }

        return null;
    }

    private string? FromOutside(List<Type?> places, List<Expr> values)
    {
        for (var position = 0; position < places.Count; position++)
        {
            if (places[position] is not { } place || !HoldsData(place)) continue;

            var value = position < values.Count ? values[position] : values.LastOrDefault();
            if (value != null && IsUntyped(value, position - values.Count + 1)) return Outside(value, place);
        }

        return null;
    }

    private string? FieldsFromOutside(TableConstructorExpr table)
    {
        if (TypeOf(table.Type) is not { } type) return null;

        foreach (var field in table.Fields)
        {
            var place = field.Name == null ? null : FieldType(type, field.Name.Name);
            if (place != null && field.Value != null && FromOutside([place], [field.Value]) is { } hazard) return hazard;
        }

        return null;
    }

    private string? ReturnedFromOutside(Node node)
    {
        foreach (var (returns, body) in FunctionBodies(node))
        {
            if (TypeOf(returns) is not { } place || !HoldsData(place)) continue;

            var places = place is TupleType tuple ? tuple.Fields.Select(field => (Type?)field.Type).ToList() : [place];
            foreach (var statement in body.SelectMany(ReturnsIn))
            {
                if (FromOutside(places, statement.Values) is { } hazard) return hazard;
            }
        }

        return null;
    }

    private string? FieldDefaults(Node node)
    {
        return (node as ClassDecl)?.Fields
            .Where(field => field.DefaultValue != null)
            .Select(field => FromOutside([TypeOf(field.TypeAnnotation)], [field.DefaultValue!]))
            .FirstOrDefault(hazard => hazard != null);
    }

    private string? ComputedName(IndexAccessExpr access)
    {
        if (access.Index is StringLiteralExpr || TypeOf(access.Object.Type) is not { } receiver || !Owns(receiver)) return null;
        return $"{_snapshot.Describe(access.Span)} looks up a field of '{Show(receiver)}' by a name known only at runtime";
    }

    private string? InMethodCall(MethodCallExpr call)
    {
        if (TypeOf(call.Object.Type) is not { } receiver) return null;

        var signature = call.Extension?.Signature ?? MemberResolver.FindMethod(receiver, call.MethodName.Name, _snapshot.Types);
        var offset = signature is { ParamNames: ["self", ..] } ? 1 : 0;
        return InCall(call.Arguments, signature, _snapshot.Names.MembersOf(receiver, call.MethodName.Name).FirstOrDefault(), offset);
    }

    /// <summary>
    /// A value of unknown type handed to a parameter whose type has the name, or a value with the
    /// name handed to code outside the project that sees no more than a table in it.
    /// </summary>
    private string? InCall(List<Expr> arguments, FunctionType? signature, NameTarget? callee, int offset)
    {
        for (var position = 0; signature != null && position < arguments.Count; position++)
        {
            var place = position + offset < signature.ParamTypes.Count ? signature.ParamTypes[position + offset] : signature.VarargType;
            if (place == null) continue;
            if (HoldsData(place) && IsUntyped(arguments[position], 0)) return Outside(arguments[position], place);
            if (!_isData || callee == null || !IsUntyped(place) || TypeOf(arguments[position].Type) is not { } given || !Holds(given)) continue;
            if (ReadsNames(callee)) return $"{_snapshot.Describe(arguments[position].Span)} hands '{Show(given)}' to code that may read its fields by name";
        }

        return null;
    }

    /// <summary>Whether <paramref name="callee"/> lies outside the project and is not known to leave names alone, as most of Lua's own functions do.</summary>
    private bool ReadsNames(NameTarget callee)
    {
        var declarations = _snapshot.Names.DeclarationsOf(callee);
        if (declarations.Count == 0) return false;
        if (!declarations.Any(declaration => IsStandardLibrary(declaration.Span.File))) return declarations.All(declaration => _snapshot.IsOutside(declaration));
        return callee is SymbolTarget && declarations.Any(declaration => NameReaders.Contains(declaration.Name));
    }

    private static bool IsStandardLibrary(string? file) => file != null && Path.GetFileName(file) == "std.d.neb";

    private NameTarget? CalleeOf(Expr callee)
    {
        return callee switch
        {
            NameExpr name when name.Name.Sym != SymID.Invalid => _snapshot.Names.TargetOf(_snapshot.Origin(name.Name.Sym)),
            DotAccessExpr access when TypeOf(access.Object.Type) is { } receiver => _snapshot.Names.MembersOf(receiver, access.FieldName.Name).FirstOrDefault(),
            _ => null,
        };
    }

    private string Outside(Expr value, Type place)
    {
        return $"{_snapshot.Describe(value.Span)} takes a value of unknown type for '{Show(place)}', so its fields may have been named elsewhere";
    }

    private static FunctionType? ConstructorOf(Type? type) => (type as ClassType)?.ConstructorType;

    private bool IsUntyped(Expr value, int position)
    {
        if (value is TableConstructorExpr or FunctionDefExpr or NilLiteralExpr || TypeOf(value.Type) is not { } type) return false;
        if (type is not TupleType tuple) return position <= 0 && type.Kind == TypeKind.PrimitiveAny;

        var field = position < tuple.Fields.Count ? tuple.Fields[Math.Max(position, 0)] : tuple.Fields.LastOrDefault();
        return field != null && (field.Type is VariadicType variadic ? variadic.ElementType : field.Type).Kind == TypeKind.PrimitiveAny;
    }

    private static bool IsUntyped(Type place)
    {
        return place switch
        {
            TableArrayType array => IsUntyped(array.ElementType),
            TableMapType map => IsUntyped(map.ValueType),
            VariadicType variadic => IsUntyped(variadic.ElementType),
            UnionType union => union.Types.Any(IsUntyped),
            TypeParameterType => true,
            _ => place.Kind == TypeKind.PrimitiveAny,
        };
    }

    /// <summary>Whether a value of <paramref name="type"/> has the name itself.</summary>
    private bool Owns(Type type) => _snapshot.Names.MembersOf(type, _name).Any(_targets.Contains);

    /// <summary>
    /// Whether a value of <paramref name="type"/> has the name somewhere in it as a plain table. An
    /// object of a class is made by the class, which the change covers.
    /// </summary>
    private bool HoldsData(Type type) => type is not ClassType && Holds(type);

    /// <summary>Whether a value of <paramref name="type"/> has the name itself or in something it holds.</summary>
    private bool Holds(Type type)
    {
        if (_holds.TryGetValue(type, out var known)) return known;

        _holds[type] = false;
        return _holds[type] = _owners.Contains(NameResolver.Definition(type)) || type switch
        {
            UnionType union => union.Types.Any(Holds),
            TableArrayType array => Holds(array.ElementType),
            TableMapType map => Holds(map.ValueType),
            VariadicType variadic => Holds(variadic.ElementType),
            TupleType tuple => tuple.Fields.Any(field => Holds(field.Type)),
            StructType structType => structType.Fields.Any(field => Holds(field.Type)),
            InterfaceType interfaceType => interfaceType.Fields.Values.Any(field => Holds(field.Type)) || interfaceType.BaseInterfaces.Any(Holds),
            ClassType classType => classType.InstanceFields.Values.Any(field => Holds(field.Type)) || classType.BaseClass != null && Holds(classType.BaseClass),
            _ => false,
        };
    }

    private static bool IsField(Type owner, string name)
    {
        return owner switch
        {
            StructType => true,
            InterfaceType interfaceType => interfaceType.Fields.ContainsKey(name),
            ClassType classType => classType.InstanceFields.ContainsKey(name),
            _ => false,
        };
    }

    private static Type? FieldType(Type type, string name)
    {
        return type switch
        {
            StructType structType => structType.Fields.Find(field => field.Name.Name == name)?.Type,
            InterfaceType interfaceType => interfaceType.Fields.GetValueOrDefault(name)?.Type,
            _ => null,
        };
    }

    private static IEnumerable<(TypeRef? Returns, IEnumerable<Node?> Body)> FunctionBodies(Node node)
    {
        return node switch
        {
            FunctionDecl function => [(function.ReturnType, function.Body.Append<Node?>(function.ReturnStmt))],
            LocalFunctionDecl function => [(function.ReturnType, function.Body.Append<Node?>(function.ReturnStmt))],
            FunctionDefExpr function => [(function.ReturnType, function.Body.Append<Node?>(function.ReturnStmt))],
            ClassDecl classDecl => classDecl.Methods.Select(method => (method.ReturnType, method.Body.Append<Node?>(method.ReturnStmt)))
                .Concat(classDecl.Accessors.Select(accessor => (accessor.ReturnType, accessor.Body.Append<Node?>(accessor.ReturnStmt)))),
            InterfaceDecl interfaceDecl => interfaceDecl.Methods.Select(method => ((TypeRef?)method.ReturnType, (method.Body ?? []).Append<Node?>(method.ReturnStmt))),
            ExtendDecl extend => extend.Methods.Select(method => (method.ReturnType, method.Body.Append<Node?>(method.ReturnStmt))),
            _ => [],
        };
    }

    private static IEnumerable<ReturnStmt> ReturnsIn(Node? node)
    {
        return node switch
        {
            null or FunctionDecl or LocalFunctionDecl or FunctionDefExpr => [],
            ReturnStmt statement => [statement],
            _ => NodeTree.Children(node).SelectMany(ReturnsIn),
        };
    }

    private IEnumerable<T> Nodes<T>() where T : Node
    {
        return _snapshot.ProjectResults().SelectMany(file => NodeTree.Index(file.Hir).Values).OfType<T>();
    }

    private string Show(Type type) => NebraProject.FormatType(_snapshot.Types, type);

    private Type? TypeOf(TypeRef? reference) => reference == null ? null : TypeOf(reference.ResolvedType);

    private Type? TypeOf(TypID id) => id != TypID.Invalid && _snapshot.Types.GetByID(id, out var type) ? type : null;
}
