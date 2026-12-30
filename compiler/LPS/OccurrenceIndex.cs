using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>A place a name is written at in a file of the project, and what it stands for there.</summary>
public sealed record Occurrence(AnalysisResult File, WrittenName Written, IReadOnlyList<NameTarget> Targets)
{
    public string Name => Written.Name.Name;

    /// <summary>Whether what the name stands for is introduced here rather than used.</summary>
    public bool IsDeclaration => Written.Role is WrittenRole.Declaration or WrittenRole.TypeParameter or WrittenRole.MemberDeclaration or WrittenRole.StructField or WrittenRole.FunctionPath or WrittenRole.Label
        && Written.Owner is not ImportStmt;

    /// <summary>The place of the name itself, without the quotes of a text that names a member.</summary>
    public TextSpan Span
    {
        get
        {
            var span = Written.Name.Span;
            return Written.Role is WrittenRole.IndexKey or WrittenRole.TypeKey && span.EndCol - span.StartCol == Name.Length + 2
                ? new TextSpan(span.File, span.StartLn, span.StartCol + 1, span.EndLn, span.EndCol - 1)
                : span;
        }
    }

    /// <summary>Whether <paramref name="target"/>, an expression of the file, is what an assignment writes to.</summary>
    public bool IsAssigned(Expr target) => File.AssignedExpressions.Contains(target);
}

/// <summary>
/// Every place a name is written at in the files of a project, grouped by what the names stand
/// for. Finding the references of a name, marking its occurrences and renaming it all read this one
/// index. A member stands for the same member in the classes and interfaces that inherit or
/// implement it, and in the table types whose tables are used as one another.
/// </summary>
public sealed class OccurrenceIndex
{
    private readonly WorkspaceSnapshot _snapshot;
    private readonly NameResolver _names;
    private readonly ReflectionNames _reflected;
    private readonly TargetGroups _spelling = new();
    private readonly TargetGroups _meaning = new();
    private readonly Dictionary<NameRef, Occurrence> _byName = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Node> _scoped;
    private readonly ILookup<NameTarget, Occurrence> _bySpelling;
    private readonly ILookup<NameTarget, Occurrence> _byMeaning;

    /// <summary>Every occurrence, file by file in the order the names are written.</summary>
    public IReadOnlyList<Occurrence> All { get; }

    public OccurrenceIndex(WorkspaceSnapshot snapshot)
    {
        _snapshot = snapshot;
        _names = snapshot.Names;
        _reflected = new ReflectionNames(snapshot);
        All = snapshot.ProjectResults().OrderBy(file => file.FilePath, StringComparer.Ordinal).SelectMany(OccurrencesIn).ToList();
        foreach (var occurrence in All) _byName.TryAdd(occurrence.Written.Name, occurrence);

        _scoped = ScopedIn(snapshot.ProjectResults().Select(file => file.Hir));

        LinkOccurrences();
        LinkLineages();
        LinkShapes();
        LinkInterfaceDeclarations();
        LinkGlobals();
        _meaning.Include(_spelling);
        LinkAliases();
        _spelling.Settle();
        _meaning.Settle();

        _bySpelling = All.Where(occurrence => occurrence.Targets.Count > 0).ToLookup(occurrence => _spelling.GroupOf(occurrence.Targets[0]));
        _byMeaning = All.Where(occurrence => occurrence.Targets.Count > 0).ToLookup(occurrence => _meaning.GroupOf(occurrence.Targets[0]));
    }

    /// <summary>
    /// The occurrence at the one-based position of <paramref name="file"/>, or null when no name is
    /// written there. A text counts when it names a member, as in <c>point["x"]</c>, or a declaration,
    /// as in <c>reflect.get("main::Point")</c>.
    /// </summary>
    public Occurrence? At(AnalysisResult file, int line, int col)
    {
        if (NodeFinder.FindName(file.Hir, line, col) is { } written) return _byName.GetValueOrDefault(written.Name);

        var key = All.FirstOrDefault(occurrence => ReferenceEquals(occurrence.File, file) && occurrence.Written.Role is WrittenRole.IndexKey or WrittenRole.TypeKey or WrittenRole.ReflectionId or WrittenRole.AnnotationArgument
            && occurrence.Written.Name.Span is var span && span.StartLn == line && span.StartCol <= col && col <= span.EndCol);
        return key != null && key.Targets.Any(target => target is MemberTarget or SymbolTarget or AnnotationParameterTarget) ? key : null;
    }

    /// <summary>
    /// The occurrences that have to be written alike: those that stand for the same thing as
    /// <paramref name="occurrence"/>, without the names an import gives it with <c>as</c>.
    /// </summary>
    public IReadOnlyList<Occurrence> WrittenAlike(Occurrence occurrence)
    {
        return occurrence.Targets.Count == 0 ? [occurrence] : _bySpelling[_spelling.GroupOf(occurrence.Targets[0])].ToList();
    }

    /// <summary>
    /// The occurrences that stand for the same thing as <paramref name="occurrence"/>, whatever name
    /// an import gives it.
    /// </summary>
    public IReadOnlyList<Occurrence> MeaningTheSame(Occurrence occurrence)
    {
        return occurrence.Targets.Count == 0 ? [occurrence] : _byMeaning[_meaning.GroupOf(occurrence.Targets[0])].ToList();
    }

    /// <summary>Everything the names written like <paramref name="occurrence"/> stand for.</summary>
    public IReadOnlyList<NameTarget> TargetsAlike(Occurrence occurrence)
    {
        return occurrence.Targets.Count == 0 ? [] : _spelling.MembersOf(_spelling.GroupOf(occurrence.Targets[0]));
    }

    /// <summary>
    /// One target standing for all that have to be written like <paramref name="target"/>; equal for
    /// two targets of the same group.
    /// </summary>
    public NameTarget GroupOf(NameTarget target) => _spelling.GroupOf(target);

    private IEnumerable<Occurrence> OccurrencesIn(AnalysisResult file)
    {
        return NameWalker.In(file.Hir).Concat(_reflected.In(file)).Concat(AnnotationArgumentNames.In(file))
            .OrderBy(written => written.Name.Span.StartLn)
            .ThenBy(written => written.Name.Span.StartCol)
            .Select(written => new Occurrence(file, written, TargetsOf(file, written)));
    }

    private IReadOnlyList<NameTarget> TargetsOf(AnalysisResult file, WrittenName written)
    {
        if (written is not { Role: WrittenRole.ReflectionId, Owner: StringLiteralExpr text }) return _names.TargetsOf(file, written);
        return _reflected.TargetOf(text) is { } declared ? [declared] : [];
    }

    /// <summary>
    /// Links what one name stands for at once, and the fields of a table that gets more of them, which
    /// has another type after each addition but keeps the names its fields were introduced with.
    /// </summary>
    private void LinkOccurrences()
    {
        var fields = new Dictionary<NameRef, NameTarget>(ReferenceEqualityComparer.Instance);
        foreach (var target in All.SelectMany(occurrence => occurrence.Targets.Select(target => (First: occurrence.Targets[0], Other: target))))
        {
            _spelling.Link(target.First, target.Other);
            if (target.Other is not MemberTarget { Owner: StructType } member) continue;

            foreach (var name in _names.DeclarationsOf(member))
            {
                if (!fields.TryAdd(name, member)) _spelling.Link(fields[name], member);
            }
        }
    }

    /// <summary>
    /// Links a member with those of the same name in everything a class or interface inherits from,
    /// also when the class only brings the two together, as one that extends a base and implements
    /// an interface the base happens to fulfil.
    /// </summary>
    private void LinkLineages()
    {
        foreach (var type in _snapshot.Types.All.Where(type => type is ClassType or InterfaceType && ReferenceEquals(NameResolver.Definition(type), type)))
        {
            var declared = NameResolver.Lineage(type).Distinct()
                .SelectMany(owner => NameResolver.DeclaredMembers(owner).Select(name => new MemberTarget(owner, name)))
                .GroupBy(member => member.Name);
            foreach (var members in declared)
            {
                foreach (var member in members.Skip(1)) _spelling.Link(members.First(), member);
            }
        }
    }

    private void LinkShapes()
    {
        var visited = new HashSet<(Type, Type)>();
        foreach (var (value, place) in _snapshot.Types.SharedShapes) LinkShapes(value, place, visited);
        foreach (var cast in _snapshot.ProjectResults().SelectMany(file => NodeTree.Index(file.Hir).Values).OfType<TypeCastExpr>())
        {
            if (TypeOf(cast.Inner.Type) is { } value && TypeOf(cast.TargetType.ResolvedType) is { } place) LinkShapes(value, place, visited);
        }
    }

    /// <summary>
    /// Links the fields of two types that describe the same tables, down to the types of the fields
    /// themselves.
    /// </summary>
    private void LinkShapes(Type value, Type place, HashSet<(Type, Type)> visited)
    {
        if (ReferenceEquals(value, place) || !visited.Add((value, place))) return;

        switch (value, place)
        {
            case (UnionType union, _):
                foreach (var member in union.Types) LinkShapes(member, place, visited);
                break;
            case (_, UnionType union):
                foreach (var member in union.Types) LinkShapes(value, member, visited);
                break;
            case (TableArrayType values, TableArrayType places):
                LinkShapes(values.ElementType, places.ElementType, visited);
                break;
            case (TableMapType values, TableMapType places):
                LinkShapes(values.ValueType, places.ValueType, visited);
                break;
            case (StructType, StructType or InterfaceType) or (InterfaceType, StructType):
                foreach (var name in NamesOf(value).Intersect(NamesOf(place)))
                {
                    foreach (var target in _names.MembersOf(value, name).Concat(_names.MembersOf(place, name)))
                    {
                        _spelling.Link(_names.MembersOf(value, name)[0], target);
                    }

                    if (FieldType(value, name) is { } valueField && FieldType(place, name) is { } placeField) LinkShapes(valueField, placeField, visited);
                }
                break;
        }
    }

    /// <summary>Links the declarations of an interface written in several parts, which make one type.</summary>
    private void LinkInterfaceDeclarations()
    {
        var parts = All.Where(occurrence => occurrence.Written is { Role: WrittenRole.Declaration, Owner: InterfaceDecl } && occurrence.Targets.Count > 0)
            .GroupBy(occurrence => _names.TypeOf(occurrence.Written.Name.Sym));
        foreach (var part in parts.Where(part => part.Key != null))
        {
            foreach (var occurrence in part.Skip(1)) _spelling.Link(part.First().Targets[0], occurrence.Targets[0]);
        }
    }

    /// <summary>
    /// Links what shares a global of the Lua state: the functions declared without <c>local</c> or
    /// <c>export</c>, the declarations describing them to other files, and the fields of <c>_G</c>.
    /// </summary>
    private void LinkGlobals()
    {
        foreach (var globals in All.Where(IsGlobal).GroupBy(occurrence => occurrence.Name))
        {
            foreach (var occurrence in globals.Skip(1)) _spelling.Link(globals.First().Targets[0], occurrence.Targets[0]);
        }
    }

    /// <summary>Whether <paramref name="occurrence"/> introduces a global of the Lua state or reads one from <c>_G</c>.</summary>
    public bool IsGlobal(Occurrence occurrence)
    {
        if (occurrence.Targets.Count == 0) return false;

        return occurrence.Written switch
        {
            { Role: WrittenRole.Declaration, Owner: FunctionDecl or DeclareFunctionDecl or DeclareVariableDecl } => DeclaresGlobal(occurrence.Written, _scoped),
            _ => occurrence.Targets.Any(target => target is PathTarget path && !path.Path.Contains('.')
                && _snapshot.TryGetSymbol(path.Root, out var root) && root.Name == "_G"),
        };
    }

    /// <summary>Whether <paramref name="occurrence"/> gives a global its name, a class or an enum of the host included.</summary>
    public bool NamesGlobal(Occurrence occurrence) => IsGlobal(occurrence) || IsTypeOfHost(occurrence.Written, _scoped);

    /// <summary>Whether a library outside the project makes <paramref name="name"/> a global, as the standard library does with <c>print</c>.</summary>
    public bool IsGlobalOutside(string name)
    {
        var programs = _snapshot.LibraryPrograms().ToList();
        var scoped = ScopedIn(programs);
        return programs.SelectMany(NameWalker.In).Any(written => written.Name.Name == name && (DeclaresGlobal(written, scoped) || IsTypeOfHost(written, scoped)));
    }

    private static bool DeclaresGlobal(WrittenName written, HashSet<Node> scoped)
    {
        return written is { Role: WrittenRole.Declaration, Owner: FunctionDecl or DeclareFunctionDecl or DeclareVariableDecl } && !scoped.Contains((Node)written.Owner);
    }

    /// <summary>Whether <paramref name="written"/> declares a class or an enum the host has as a global table.</summary>
    private static bool IsTypeOfHost(WrittenName written, HashSet<Node> scoped)
    {
        return written is { Role: WrittenRole.Declaration, Owner: ClassDecl { IsDeclare: true } or EnumDecl { IsDeclare: true } } && !scoped.Contains((Node)written.Owner);
    }

    /// <summary>The declarations that belong to a module: what a file exports and what a <c>declare module</c> holds.</summary>
    private static HashSet<Node> ScopedIn(IEnumerable<IRScript> programs)
    {
        return programs
            .SelectMany(program => program.Body)
            .SelectMany(statement => statement switch
            {
                ExportStmt export => [export.Declaration],
                DeclareModuleDecl module => module.Members,
                _ => Enumerable.Empty<Node>(),
            })
            .ToHashSet<Node>(ReferenceEqualityComparer.Instance);
    }

    private void LinkAliases()
    {
        foreach (var occurrence in All.Where(occurrence => occurrence.Written.Role == WrittenRole.Declaration && occurrence.Targets.Count > 0))
        {
            if (occurrence.Written.Owner is not ImportStmt import) continue;
            var specifier = import.Specifiers.Find(specifier => ReferenceEquals(specifier.Alias, occurrence.Written.Name));
            if (specifier == null || !_byName.TryGetValue(specifier.Name, out var imported) || imported.Targets.Count == 0) continue;
            _meaning.Link(imported.Targets[0], occurrence.Targets[0]);
        }
    }

    private IEnumerable<string> NamesOf(Type type)
    {
        return type is StructType ? NameResolver.DeclaredMembers(type) : NameResolver.Lineage(type).SelectMany(NameResolver.DeclaredMembers).Distinct();
    }

    private static Type? FieldType(Type type, string name)
    {
        return type switch
        {
            StructType structType => structType.Fields.Find(field => field.Name.Name == name)?.Type,
            InterfaceType interfaceType => Type.BaseInterfacesOf(interfaceType).Prepend(interfaceType)
                .Select(owner => owner.Fields.GetValueOrDefault(name)?.Type).FirstOrDefault(field => field != null),
            _ => null,
        };
    }

    private Type? TypeOf(TypID id) => id != TypID.Invalid && _snapshot.Types.GetByID(id, out var type) ? type : null;

    /// <summary>Targets put into groups by linking them two at a time.</summary>
    private sealed class TargetGroups
    {
        private readonly Dictionary<NameTarget, NameTarget> _parents = [];
        private ILookup<NameTarget, NameTarget>? _members;

        public NameTarget GroupOf(NameTarget target)
        {
            var root = target;
            while (_parents.TryGetValue(root, out var parent) && parent != root) root = parent;
            while (_parents.TryGetValue(target, out var next) && next != root)
            {
                _parents[target] = root;
                target = next;
            }

            return root;
        }

        public void Link(NameTarget first, NameTarget second)
        {
            var left = GroupOf(first);
            var right = GroupOf(second);
            _parents.TryAdd(left, left);
            _parents.TryAdd(right, right);
            _parents[right] = left;
        }

        public void Include(TargetGroups other)
        {
            foreach (var target in other._parents.Keys.ToList()) Link(other.GroupOf(target), target);
        }

        /// <summary>Works out every group for good, after which reading them changes nothing and may happen from several threads.</summary>
        public void Settle()
        {
            _members = _parents.Keys.ToList().ToLookup(GroupOf);
        }

        public IReadOnlyList<NameTarget> MembersOf(NameTarget group)
        {
            return _members![group].DefaultIfEmpty(group).ToList();
        }
    }
}
