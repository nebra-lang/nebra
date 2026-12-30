using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>
/// Finds what the types of a program cannot vouch for when a name written in tables or reachable
/// through them changes: places that read it from a value of unknown type, that take a table from
/// outside the program for one with the name, or that treat names as data.
/// </summary>
internal sealed partial class RenameHazards
{
    private static readonly string[] NameReaders = ["pairs", "next", "rawget", "rawset"];

    private readonly WorkspaceSnapshot _snapshot;
    private readonly OccurrenceIndex _index;
    private readonly HashSet<NameTarget> _targets;
    private readonly HashSet<Type> _owners;
    private readonly Dictionary<Type, bool> _holds = [];
    private readonly ReflectionNames _reflected;
    private readonly Occurrence _renamed;
    private readonly string _name;
    private readonly bool _isData;

    public RenameHazards(WorkspaceSnapshot snapshot, Occurrence renamed)
    {
        _snapshot = snapshot;
        _index = snapshot.Occurrences;
        _reflected = new ReflectionNames(snapshot);
        _targets = _index.TargetsAlike(renamed).ToHashSet();
        _owners = _targets.OfType<MemberTarget>().Select(member => member.Owner).Where(owner => owner is not EnumType).ToHashSet();
        _renamed = renamed;
        _name = renamed.Name;
        _isData = _owners.Any(owner => IsField(owner, _name));
    }

    /// <summary>The first thing that keeps the name from being changed safely, or null when there is none.</summary>
    public string? Find()
    {
        if (MapWithTheName() is { } map)
        {
            return $"'{_name}' is a key of a map, '{Show(map)}'. The keys of a map are data, which the program may list or put together at runtime";
        }

        if (_targets.OfType<PathTarget>().FirstOrDefault(path => !IsFollowed(path)) is { } path && !_index.WrittenAlike(_renamed).Any(_index.IsGlobal))
        {
            return $"the type of the value does not say where '{path.Path.Split('.')[^1]}' is declared";
        }

        if (LooseUse() is { } use)
        {
            return $"'{_name}' is also used at {_snapshot.Describe(use)} on a value of unknown type, which may be the same one. Give that value a type first";
        }

        if (_reflected.PutsTogether(_targets) is { } id)
        {
            return $"{_snapshot.Describe(id.Span)} puts an id for 'reflect' together at runtime, which may be the one of '{_name}'";
        }

        if ((NameAsText() ?? Implemented()) is { } text) return text;

        if (_owners.Count == 0 && !_targets.OfType<PathTarget>().Any()) return null;
        if (_snapshot.Types.SharedShapes.Any(shape => shape.Place is TableMapType && _owners.Contains(NameResolver.Definition(shape.Value))))
        {
            return $"tables with '{_name}' are also used as a map from strings, where the name is a key";
        }

        if (_snapshot.Types.All.OfType<KeyOfType>().FirstOrDefault(keys => Owns(keys.Target)) is { } named)
        {
            return $"the names of the fields of '{Show(named.Target)}' are used as values with 'keyof'";
        }

        return _snapshot.ProjectResults().Select(FindIn).FirstOrDefault(hazard => hazard != null) ?? ThroughUnknown();
    }

    /// <summary>The map the renamed name is a key of, wherever it is written.</summary>
    private Type? MapWithTheName()
    {
        return _index.WrittenAlike(_renamed)
            .Where(occurrence => !_index.IsGlobal(occurrence) && occurrence.Written.Role != WrittenRole.TypeKey)
            .Select(HolderOf)
            .FirstOrDefault(holder => holder is UnionType union ? union.Types.Any(IsMap) : IsMap(holder));
    }

    /// <summary>Whether <paramref name="type"/> says of a table that its keys are data. The type <c>table</c> says nothing about it.</summary>
    private static bool IsMap(Type? type) => type is TableMapType { IsTable: false };

    /// <summary>
    /// A use of the name on a value whose type does not say what it is, unless the value is a table
    /// that was written in place and stays the variable's own.
    /// </summary>
    private TextSpan? LooseUse()
    {
        var isReachable = _owners.Count > 0 || _targets.Any(target => target is PathTarget) || IsExported();
        if (!isReachable) return null;

        return _index.All
            .Where(occurrence => occurrence.Name == _name && occurrence.Written.Role != WrittenRole.TypeKey && !IsMap(HolderOf(occurrence)))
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

    /// <summary>A text equal to the name in a program that asks for the names of its declarations with <c>typeof</c>, <c>reflect</c> or <c>pairs</c>.</summary>
    private string? NameAsText()
    {
        var isClass = _targets.OfType<SymbolTarget>().Any(target => _snapshot.TryGetSymbol(target.Symbol, out var symbol) && symbol.Kind is SymbolKind.Class or SymbolKind.Enum);
        var source = isClass && Nodes<TypeOfExpr>().Any() ? "what 'typeof' gives, which is the name of the type"
            : _targets.Any(_reflected.ReadsNameOf) ? "the names 'reflect' gives"
            : Listed() is { } listed ? $"the names in '{listed}', which the program goes through" : null;
        if (source == null) return null;

        var keys = _index.WrittenAlike(_renamed).Where(occurrence => occurrence.Written.Role == WrittenRole.IndexKey).Select(occurrence => occurrence.Written.Name.Span).ToHashSet();
        return Nodes<StringLiteralExpr>().FirstOrDefault(text => text.Value == _name && !keys.Contains(text.Span)) is { } text
            ? $"the text \"{_name}\" at {_snapshot.Describe(text.Span)} may be compared with {source}"
            : null;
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
            if (node is IndexAccessExpr access && ComputedName(file, access) is { } computed) return computed;

            foreach (var flow in FlowsOf(node))
            {
                if (flow.IsUntyped && HoldsData(flow.Place)) return Outside(flow);
                if (flow.Callee != null && IsData && IsUntyped(flow.Place) && Carries(file, flow) && ReadsNames(flow.Callee) && !IsAroundIt(flow))
                {
                    return $"{_snapshot.Describe(flow.Span)} hands '{Show(flow.Given!)}' to code that may read its fields by name";
                }
            }
        }

        return null;
    }

    private string? ComputedName(AnalysisResult file, IndexAccessExpr access)
    {
        if (!MayNameField(access) || TypeOf(access.Object.Type) is not { } receiver) return null;
        if (!Owns(receiver) && !_targets.OfType<PathTarget>().Any(path => IsTableOf(file, access.Object, path))) return null;
        return $"{_snapshot.Describe(access.Span)} looks up a field of '{Show(receiver)}' by a name known only at runtime";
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

    private string Outside(Flow flow)
    {
        return $"{_snapshot.Describe(flow.Span)} takes a value of unknown type for '{Show(flow.Place)}', so its fields may have been named elsewhere";
    }

    private bool IsUntyped(Expr value, int position)
    {
        if (value is TableConstructorExpr or FunctionDefExpr or NilLiteralExpr || TypeOf(value.Type) is not { } type) return false;
        if (type is not TupleType tuple) return position <= 0 && SaysNothing(type);

        var field = position < tuple.Fields.Count ? tuple.Fields[Math.Max(position, 0)] : tuple.Fields.LastOrDefault();
        return field != null && SaysNothing(field.Type is VariadicType variadic ? variadic.ElementType : field.Type);
    }

    private static bool SaysNothing(Type type) => type.Kind == TypeKind.PrimitiveAny || type is TableMapType { IsTable: true };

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
    private bool HoldsData(Type type) => type is not (ClassType or ClassTableType) && Holds(type);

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
            ClassTableType table => Holds(table.Class),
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
