using System.Collections.Concurrent;
using Nebra.Compiler;
using Nebra.Compiler.Passes;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>
/// Tells what the names of a snapshot stand for: names bound to symbols, members through the type
/// of the value they are read from, names taken from a module, labels and the fields of plain
/// tables. Every feature that follows a name asks here, so they agree on what it means.
/// </summary>
public sealed class NameResolver(WorkspaceSnapshot snapshot)
{
    private readonly ConcurrentDictionary<PreparsedFile, ILookup<ScopeID, LabelStmt>> _labels = new();
    private readonly ConcurrentDictionary<PreparsedFile, Dictionary<Expr, SymID>> _tableVariables = new();
    private readonly ConcurrentDictionary<ResolvedImport, IReadOnlyDictionary<string, SymID>> _exports = new(ReferenceEqualityComparer.Instance);
    private readonly Lazy<ILookup<(NodeID, string), SymID>> _declared = new(() =>
        snapshot.Symbols.Where(symbol => symbol.DeclaringNode != NodeID.Invalid).ToLookup(symbol => (symbol.DeclaringNode, symbol.Name), symbol => symbol.ID));

    private readonly Lazy<ILookup<(ScopeID, string), Symbol>> _functions = new(() =>
        snapshot.Symbols.Where(symbol => symbol.Kind == SymbolKind.Function).ToLookup(symbol => (symbol.Owner, symbol.Name)));

    private readonly Lazy<ILookup<NodeID, NameRef>> _typeParameters = new(() =>
        snapshot.Nodes.SelectMany(WrittenTypes.TypeParamsOf).ToLookup(parameter => parameter.ID, parameter => parameter.Name));

    private Dictionary<NameTarget, List<NameRef>>? _tableFields;
    private Dictionary<NameRef, FunctionDecl>? _tableFunctions;

    /// <summary>
    /// What <paramref name="written"/> in <paramref name="file"/> stands for. More than one target
    /// means the name stands for all of them at once, as the name of an import does for the import
    /// and what it imports, or a member of a union for that member of each of its types. No target
    /// means the name is not known to the program.
    /// </summary>
    public IReadOnlyList<NameTarget> TargetsOf(AnalysisResult file, WrittenName written)
    {
        return Targets(file, written).Distinct().ToList();
    }

    /// <summary>
    /// The targets of the member <paramref name="name"/> of a value of type <paramref name="type"/>;
    /// none when the type has no such member.
    /// </summary>
    public IReadOnlyList<NameTarget> MembersOf(Type type, string name)
    {
        return Members(type, name, []).Distinct().ToList();
    }

    /// <summary>The names <paramref name="target"/> is declared under, those in libraries included.</summary>
    public IReadOnlyList<NameRef> DeclarationsOf(NameTarget target)
    {
        return target switch
        {
            SymbolTarget symbol => DeclarationsOf(symbol.Symbol),
            MemberTarget { Owner: ClassType owner } member => MemberDeclarations(owner.DeclaredAt, owner.MemberDeclarations, member.Name),
            MemberTarget { Owner: InterfaceType owner } member => MemberDeclarations(owner.DeclaredAt, owner.MemberDeclarations, member.Name),
            MemberTarget { Owner: StructType owner } member => FieldDeclarations(owner, member.Name),
            MemberTarget { Owner: EnumType owner } member => EnumMemberDeclarations(owner, member.Name),
            ExtensionTarget extension => [extension.Member.Name],
            UnboundTarget unbound => [unbound.Name],
            LabelTarget label => [label.Label.Name],
            AnnotationParameterTarget parameter => snapshot.Annotations.TryGet(parameter.Annotation, out var annotation) && annotation.Parameters.Find(declared => declared.Name == parameter.Name)?.Span is { } place
                ? [new NameRef(parameter.Name, place)]
                : [],
            PathTarget path => LazyInitializer.EnsureInitialized(ref _tableFields, CollectTableFields)!.GetValueOrDefault(path) ?? [],
            _ => [],
        };
    }

    /// <summary>
    /// The member a type such as <c>Partial&lt;Order&gt;</c>, which is made from the members of another
    /// one, has its field <paramref name="name"/> from; null for a table type that writes the field itself.
    /// </summary>
    public MemberTarget? SourceOf(StructType type, string name)
    {
        var visited = new HashSet<Type>();
        var member = new MemberTarget(type, name);
        while (member.Owner is StructType made && !WrittenIn(made, name).Any())
        {
            if (!visited.Add(made)) return null;

            var source = snapshot.Types.SharedShapes
                .Where(shape => ReferenceEquals(shape.Value, made) && !visited.Contains(shape.Place))
                .Select(shape => MembersOf(shape.Place, name).OfType<MemberTarget>().FirstOrDefault())
                .FirstOrDefault(found => found != null);
            if (source == null) return null;
            member = source;
        }

        return ReferenceEquals(member.Owner, type) ? null : member;
    }

    private IReadOnlyList<NameRef> FieldDeclarations(StructType owner, string name)
    {
        return SourceOf(owner, name) is { } source ? DeclarationsOf(source) : WrittenIn(owner, name).ToList();
    }

    private static IEnumerable<NameRef> WrittenIn(StructType type, string name)
    {
        return type.Fields.Where(field => field.Name.Name == name && !ReferenceEquals(field.Name.Span, Diagnostics.TextSpan.Empty)).Select(field => field.Name);
    }

    /// <summary>
    /// The methods and accessors of base classes and interfaces the one declared as
    /// <paramref name="name"/> takes the place of, so that a call of them on an object of the class
    /// runs it. None for anything but a member of a class or an interface.
    /// </summary>
    public IReadOnlyList<NameRef> ReplacedBy(NameRef name)
    {
        var owner = snapshot.Nodes.FirstOrDefault(node => node switch
        {
            ClassDecl declaration => declaration.Methods.Any(method => ReferenceEquals(method.Name, name)) || declaration.Accessors.Any(accessor => ReferenceEquals(accessor.Name, name)),
            InterfaceDecl declaration => declaration.Methods.Any(method => ReferenceEquals(method.Name, name)),
            _ => false,
        });
        var type = owner switch
        {
            ClassDecl declaration => TypeOf(declaration.Name.Sym),
            InterfaceDecl declaration => TypeOf(declaration.Name.Sym),
            _ => null,
        };
        if (type == null) return [];

        return owner is ClassDecl { Accessors: var accessors } && accessors.Find(accessor => ReferenceEquals(accessor.Name, name)) is { } own
            ? Ancestors(type).Select(DeclarationOf).OfType<ClassDecl>().SelectMany(ancestor => ancestor.Accessors).Where(accessor => accessor.Kind == own.Kind && accessor.Name.Name == name.Name).Select(accessor => accessor.Name).ToList()
            : CallSignatures.Replaced(this, type, Ancestors(type), name).Select(method => method.Declaration).OfType<NameRef>().ToList();
    }

    /// <summary>The base classes and interfaces of <paramref name="type"/> with the type arguments it gives them.</summary>
    private static IEnumerable<Type> Ancestors(Type type)
    {
        switch (type)
        {
            case ClassType classType:
                for (var current = classType.BaseClass; current != null; current = current.BaseClass) yield return current;
                foreach (var implemented in Type.ImplementedInterfaces(classType)) yield return implemented;
                break;
            case InterfaceType interfaceType:
                foreach (var extended in Type.BaseInterfacesOf(interfaceType)) yield return extended;
                break;
        }
    }

    /// <summary>
    /// The function <paramref name="name"/> is written in the head of, as <c>start</c> is in
    /// <c>function game.start()</c>, or null when it names anything else.
    /// </summary>
    public FunctionDecl? TableFunction(NameRef name)
    {
        return LazyInitializer.EnsureInitialized(ref _tableFunctions, () => CollectTableFunctions(snapshot))!.GetValueOrDefault(name);
    }

    /// <summary>
    /// The names <paramref name="written"/> goes to: the one its symbol is declared under, which for
    /// an import is in the module it comes from, or for a member its declaration in every type the
    /// value may have. Of several overloads it is the one a call runs, and all of them where the name
    /// is not called.
    /// </summary>
    public IReadOnlyList<NameRef> DeclarationsOf(AnalysisResult file, WrittenName written)
    {
        var single = CallSignatures.At(file, written);
        if (single?.Declaration != null && !IsInherited(written, single)) return [single.Declaration];

        var isDeclaration = written is { Role: WrittenRole.Declaration, Owner: not ImportStmt };
        if (!isDeclaration && FunctionBehind(file, written) is { } function)
        {
            var overloads = CallSignatures.Functions(file, function).Select(overload => overload.Declaration).OfType<NameRef>().ToList();
            if (overloads.Count > 1) return overloads;
        }

        if (FieldWrittenBy(file, written) is { } field) return [field];
        if (FieldFilledBy(written) is { Count: > 0 } fields) return fields.SelectMany(DeclarationsOf).Distinct<NameRef>(ReferenceEqualityComparer.Instance).ToList();

        return written.Name.Sym != SymID.Invalid
            ? DeclarationsOf(TargetOf(snapshot.Origin(written.Name.Sym)))
            : TargetsOf(file, written).SelectMany(DeclarationsOf).Distinct<NameRef>(ReferenceEqualityComparer.Instance).ToList();
    }

    /// <summary>
    /// The name at the one-based position of <paramref name="file"/>, one of an argument of an
    /// annotation included, or the text that names a member there, as in <c>point["x"]</c>; null
    /// when there is none.
    /// </summary>
    public WrittenName? NameAt(AnalysisResult file, int line, int col)
    {
        if (NodeFinder.FindName(file.Hir, line, col) is { } name) return name;
        if (NodeFinder.FindKey(file.Hir, line, col) is { } key && TargetsOf(file, key).Any(target => target is MemberTarget)) return key;
        return AnnotationArgumentNames.In(file).Cast<WrittenName?>().FirstOrDefault(argument => NodeFinder.Contains(argument!.Value.Name.Span, line, col));
    }

    /// <summary>
    /// The field of a plain table <paramref name="written"/> reads, writes or gives a value to, where
    /// the variable behind the table writes it. A key of a table that is written for no type with
    /// fields introduces the field itself. Null for the member of anything else.
    /// </summary>
    private NameRef? FieldWrittenBy(AnalysisResult file, WrittenName written)
    {
        switch (written)
        {
            case { Role: WrittenRole.TableKey or WrittenRole.IndexKey, Owner: TableConstructorExpr table }:
                if (FieldFilledBy(written).Count == 0) return written.Name;
                return table.WrittenFor is StructType && TableVariables(file).TryGetValue(table, out var variable) ? WrittenFields.OfAnnotation(snapshot, variable, written.Name.Name) : null;
            case { Role: WrittenRole.MemberAccess or WrittenRole.IndexKey, Owner: DotAccessExpr access } when TypeOf(access.Object.Type) is StructType:
                return WrittenFields.Of(snapshot, access.Object, written.Name.Name);
            case { Role: WrittenRole.IndexKey, Owner: IndexAccessExpr access } when TypeOf(access.Object.Type) is StructType:
                return WrittenFields.Of(snapshot, access.Object, written.Name.Name);
            default:
                return null;
        }
    }

    /// <summary>
    /// The members the key <paramref name="written"/> gives a value to: those of the type its table is
    /// written for, as <c>customer</c> of <c>Order</c> in <c>local order: Order = { customer = "Ann" }</c>.
    /// None for a key of a table that is written for no such type, which introduces the field itself.
    /// </summary>
    private IReadOnlyList<NameTarget> FieldFilledBy(WrittenName written)
    {
        return written is { Role: WrittenRole.TableKey or WrittenRole.IndexKey, Owner: TableConstructorExpr { WrittenFor: { } shape } } ? MembersOf(shape, written.Name.Name) : [];
    }

    /// <summary>Whether <paramref name="written"/> creates an object of a class that takes <paramref name="constructor"/> over from its base class.</summary>
    private bool IsInherited(WrittenName written, CallSignature constructor)
    {
        return written.Owner is NewExpr creation && (constructor.Owner == null || Type.ClassOf(TypeOf(creation.ClassName.Sym)) is not { } created || Definition(created) != Definition(constructor.Owner));
    }

    /// <summary>
    /// The function <paramref name="written"/> names, in the module it comes from, or null when it
    /// names anything else. A function with overloads stands for all of them.
    /// </summary>
    public SymID? FunctionBehind(AnalysisResult file, WrittenName written)
    {
        var named = TargetsOf(file, written).OfType<SymbolTarget>().Select(target => snapshot.Origin(target.Symbol)).FirstOrDefault(SymID.Invalid);
        return snapshot.TryGetSymbol(named, out var symbol) && symbol.Kind == SymbolKind.Function ? named : null;
    }

    /// <summary>
    /// The symbols the module of <paramref name="import"/> gives to those who import it, by the name
    /// they are exported under.
    /// </summary>
    public IReadOnlyDictionary<string, SymID> ExportsOf(ResolvedImport import)
    {
        return _exports.GetOrAdd(import, module => ResolveImportsPass.ExportsOf(module)?.Symbols ?? new Dictionary<string, SymID>());
    }

    /// <summary>The symbol <paramref name="declaration"/> introduces as <paramref name="name"/>, or an invalid one.</summary>
    public SymID DeclaredSymbol(Node declaration, string name) => _declared.Value[(declaration.ID, name)].FirstOrDefault(SymID.Invalid);

    /// <summary>
    /// The target of the symbol <paramref name="id"/>: a static member of a class is reachable by its
    /// bare name inside the class and stands for the member then.
    /// </summary>
    public NameTarget TargetOf(SymID id)
    {
        if (snapshot.TryGetSymbol(id, out var symbol)
            && symbol.Flags.HasFlag(SymbolFlags.Static)
            && snapshot.TryGetDeclaration(symbol.DeclaringNode, out var node)
            && node is ClassDecl classDecl
            && TypeOf(classDecl.Name.Sym) is ClassType owner)
        {
            return new MemberTarget(Definition(owner), symbol.Name);
        }

        return new SymbolTarget(id);
    }

    /// <summary>
    /// Whether <paramref name="expression"/> names a class, an interface or an enum itself, directly
    /// or through a module imported as a whole, rather than a value of it.
    /// </summary>
    public bool IsTypeName(AnalysisResult file, Expr expression)
    {
        var id = expression switch
        {
            NameExpr name => name.Name.Sym,
            DotAccessExpr access when ModuleBehind(file, access.Object) is { } module => ExportsOf(module).GetValueOrDefault(access.FieldName.Name, SymID.Invalid),
            _ => SymID.Invalid,
        };
        return snapshot.TryGetSymbol(snapshot.Origin(id), out var symbol) && symbol.Kind is SymbolKind.Class or SymbolKind.Interface or SymbolKind.Enum;
    }

    /// <summary>The declaration of the class, interface or enum <paramref name="type"/>, or null when it has none.</summary>
    public Node? DeclarationOf(Type type)
    {
        if (Definition(type).DeclaredAt is not { } name || !snapshot.TryGetSymbol(name.Sym, out var symbol)) return null;
        return snapshot.TryGetDeclaration(symbol.DeclaringNode, out var node) ? node : null;
    }

    /// <summary><paramref name="function"/> and the other functions of its name declared in the same scope of the same file, in the order they are declared in.</summary>
    public IEnumerable<Symbol> FunctionsBeside(Symbol function)
    {
        return _functions.Value[(function.Owner, function.Name)].Where(other => snapshot.FileDeclaring(other.ID) == snapshot.FileDeclaring(function.ID));
    }

    /// <summary>The type of the symbol <paramref name="id"/>, or null when it has none.</summary>
    public Type? TypeOf(SymID id)
    {
        return snapshot.TryGetSymbol(id, out var symbol) ? TypeOf(symbol.Type) : null;
    }

    /// <summary>
    /// The type of the value the export <paramref name="id"/> names, which for a class or an enum is that of the table
    /// with its members. The compiler made it for the import of the whole module.
    /// </summary>
    private Type? ValueTypeOf(SymID id)
    {
        if (!snapshot.TryGetSymbol(id, out var symbol) || TypeOf(symbol.Type) is not { } type) return null;

        return (ClassReference.KindOf(symbol), type) switch
        {
            (SymbolKind.Class, ClassType { Table: { } table }) => table,
            (SymbolKind.Enum, EnumType { Table: { } table }) => table,
            _ => type,
        };
    }

    /// <summary>
    /// The type of the value of <paramref name="expression"/>. What is reached through a module
    /// imported as a whole has no type to the compiler; it is worked out from what the module exports.
    /// </summary>
    public Type? TypeOf(AnalysisResult file, Expr expression)
    {
        var type = TypeOf(expression.Type);
        if (type != null && type.Kind != TypeKind.PrimitiveAny) return type;

        return expression switch
        {
            DotAccessExpr access when ModuleBehind(file, access.Object) is { } module =>
                ExportsOf(module).TryGetValue(access.FieldName.Name, out var exported) ? ValueTypeOf(exported) : type,
            DotAccessExpr access when TypeOf(file, access.Object) is { } receiver => MemberType(receiver, access.FieldName.Name) ?? type,
            FunctionCallExpr call when TypeOf(file, call.Callee) is FunctionType function => function.ReturnType,
            FunctionCallExpr { Callee: DotAccessExpr access } when TypeOf(file, access.Object) is { } receiver =>
                MemberResolver.FindMethod(receiver, access.FieldName.Name, snapshot.Types)?.ReturnType ?? type,
            MethodCallExpr call when TypeOf(file, call.Object) is { } receiver => MemberResolver.FindMethod(receiver, call.MethodName.Name, snapshot.Types)?.ReturnType ?? type,
            ParenExpr paren => TypeOf(file, paren.Inner),
            _ => type,
        };
    }

    /// <summary>
    /// The type of the value or table the member <paramref name="written"/> belongs to, or the type
    /// that declares it; null when it does not name a member or the type is not known.
    /// </summary>
    public Type? ReceiverOf(AnalysisResult file, WrittenName written)
    {
        return written switch
        {
            { Role: WrittenRole.MemberAccess or WrittenRole.IndexKey, Owner: DotAccessExpr access } => TypeOf(file, access.Object),
            { Role: WrittenRole.MemberAccess or WrittenRole.IndexKey, Owner: IndexAccessExpr access } => TypeOf(file, access.Object),
            { Role: WrittenRole.MemberAccess, Owner: MethodCallExpr { IsSuper: true } call } => (TypeOf(file, call.Object) as ClassType)?.BaseClass,
            { Role: WrittenRole.MemberAccess, Owner: MethodCallExpr call } => TypeOf(file, call.Object),
            { Role: WrittenRole.TableKey or WrittenRole.IndexKey, Owner: TableConstructorExpr table } => FieldFilledBy(written).Count > 0 ? table.WrittenFor : TypeOf(table.Type),
            { Role: WrittenRole.StructField, Owner: StructTypeRef structure } => TypeOf(structure.ResolvedType),
            { Role: WrittenRole.MemberDeclaration, Owner: ClassDecl declaration } => TypeOf(declaration.Name.Sym),
            { Role: WrittenRole.MemberDeclaration, Owner: InterfaceDecl declaration } => TypeOf(declaration.Name.Sym),
            { Role: WrittenRole.MemberDeclaration, Owner: EnumDecl declaration } => TypeOf(declaration.Name.Sym),
            { Role: WrittenRole.MemberDeclaration, Owner: ExtendDecl extend } => TypeOf(extend.TargetType.ResolvedType),
            { Role: WrittenRole.Use, Owner: NameExpr { Enum: { } shorthand } } => shorthand,
            _ => null,
        };
    }

    /// <summary>The class or interface an instantiation such as <c>Box&lt;number&gt;</c> was made from; any other type itself.</summary>
    public static Type Definition(Type type)
    {
        return type switch
        {
            ClassType { GenericDefinition: { } definition } => definition,
            InterfaceType { GenericDefinition: { } definition } => definition,
            ParameterizedType parameterized => Definition(parameterized.Definition),
            _ => type,
        };
    }

    /// <summary>
    /// The class or interface itself and everything it takes members from: its base classes and
    /// the interfaces it implements or extends, each as its definition, nearest first.
    /// </summary>
    public static IEnumerable<Type> Lineage(Type type)
    {
        switch (type)
        {
            case ClassType classType:
                for (var current = classType; current != null; current = current.BaseClass) yield return Definition(current);
                foreach (var implemented in Type.ImplementedInterfaces(classType)) yield return Definition(implemented);
                break;
            case InterfaceType interfaceType:
                yield return Definition(interfaceType);
                foreach (var extended in Type.BaseInterfacesOf(interfaceType)) yield return Definition(extended);
                break;
        }
    }

    /// <summary>The names of the members <paramref name="type"/> declares itself.</summary>
    public static IEnumerable<string> DeclaredMembers(Type type)
    {
        return type switch
        {
            ClassType classType => classType.MemberDeclarations.Keys,
            InterfaceType interfaceType => interfaceType.MemberDeclarations.Keys,
            StructType structType => structType.Fields.Select(field => field.Name.Name),
            EnumType enumType => enumType.Members.Select(member => member.Name),
            _ => [],
        };
    }

    private IEnumerable<NameTarget> Targets(AnalysisResult file, WrittenName written)
    {
        var name = written.Name;
        switch (written.Role)
        {
            case WrittenRole.Declaration when written.Owner is Parameter:
                return Bound(written).DefaultIfEmpty(new UnboundTarget(name));
            case WrittenRole.Declaration or WrittenRole.TypeParameter or WrittenRole.Use:
                return Bound(written);
            case WrittenRole.PredicateParameter:
                return written.Owner is Parameter parameter
                    ? Targets(file, new WrittenName(parameter.Name, WrittenRole.Declaration, parameter))
                    : [new UnboundTarget(name)];
            case WrittenRole.MemberDeclaration:
                return DeclaredMember(written);
            case WrittenRole.MemberAccess when written.Owner is DotAccessExpr access:
                return access.Extension != null ? [new ExtensionTarget(access.Extension)] : Accessed(file, access.Object, name.Name, false);
            case WrittenRole.MemberAccess when written.Owner is MethodCallExpr call:
                return call.Extension != null ? [new ExtensionTarget(call.Extension)] : Accessed(file, call.Object, name.Name, call.IsSuper);
            case WrittenRole.IndexKey when written.Owner is IndexAccessExpr access:
                return Accessed(file, access.Object, name.Name, false);
            case WrittenRole.FunctionPath:
                return FunctionPath(written);
            case WrittenRole.TableKey or WrittenRole.IndexKey when written.Owner is TableConstructorExpr table:
                return KeyOf(file, table, name.Name);
            case WrittenRole.StructField when written.Owner is StructTypeRef structure:
                return KnownOrUnknown(TypeOf(structure.ResolvedType), name.Name);
            case WrittenRole.TypeKey:
                return KnownOrUnknown(TypeOf(KeyedType(written.Owner)), name.Name);
            case WrittenRole.ImportedName when written.Owner is ImportStmt import:
                return Imported(file, import, name);
            case WrittenRole.Label:
                return [new LabelTarget((LabelStmt)written.Owner)];
            case WrittenRole.LabelUse:
                return LabelBefore(file, (GotoStmt)written.Owner) is { } label ? [new LabelTarget(label)] : [];
            case WrittenRole.AnnotationArgument when written.Owner is string annotation:
                return AnnotationCatalog.Find(file, annotation)?.Parameters.Any(parameter => parameter.Name == name.Name) == true ? [new AnnotationParameterTarget(annotation, name.Name)] : [];
            default:
                return [];
        }
    }

    private IEnumerable<NameTarget> Bound(WrittenName written)
    {
        if (written.Owner is NameExpr { Enum: { } enumType, EnumMember: { } member }) return [new MemberTarget(enumType, member.Name)];

        var symbols = new List<SymID>();
        if (written.Name.Sym != SymID.Invalid)
        {
            var home = snapshot.FileDeclaring(written.Name.Sym);
            symbols.Add(written.Name.Sym);
            symbols.AddRange((written.Name.Overloads ?? []).Where(overload => snapshot.FileDeclaring(overload) == home));
        }

        if (written.Owner is ImportStmt || symbols.Count == 0 && written.Role != WrittenRole.Use)
        {
            symbols.AddRange(_declared.Value[(((Node)written.Owner).ID, written.Name.Name)]);
        }

        return symbols.Select(TargetOf);
    }

    private IEnumerable<NameTarget> DeclaredMember(WrittenName written)
    {
        switch (written.Owner)
        {
            case ExtendDecl extend:
                return extend.Methods.Where(member => ReferenceEquals(member.Name, written.Name)).Select(member => new ExtensionTarget(member));
            case ClassDecl or InterfaceDecl or EnumDecl:
                var declared = written.Owner switch
                {
                    ClassDecl classDecl => classDecl.Name,
                    InterfaceDecl interfaceDecl => interfaceDecl.Name,
                    _ => ((EnumDecl)written.Owner).Name,
                };
                return TypeOf(declared.Sym) is { } owner ? [new MemberTarget(Definition(owner), written.Name.Name)] : [];
            default:
                return [];
        }
    }

    private IEnumerable<NameTarget> Accessed(AnalysisResult file, Expr receiver, string name, bool isSuper)
    {
        if (ModuleBehind(file, receiver) is { } module)
        {
            if (ExportsOf(module).TryGetValue(name, out var exported)) return [TargetOf(exported)];
            if (module.Module.File?.Hir.Return == null) return [new UnknownMemberTarget(name)];
        }

        var type = TypeOf(file, receiver);
        if (isSuper && type is ClassType current) type = current.BaseClass;

        var members = type == null ? [] : MembersOf(type, name);
        if (members.Count > 0) return members;
        return PathTo(file, receiver) is { } path ? [new PathTarget(path.Root, path.Prefix + name)] : [new UnknownMemberTarget(name)];
    }

    private IEnumerable<NameTarget> FunctionPath(WrittenName written)
    {
        var (path, method) = written.Owner switch
        {
            FunctionDecl function => (function.NamePath, function.MethodName),
            DeclareFunctionDecl function => (function.NamePath, function.MethodName),
            _ => ([], null),
        };
        if (path.Count == 0 || path[0].Sym == SymID.Invalid) return [new UnknownMemberTarget(written.Name.Name)];

        var names = path.Skip(1).Append(method).OfType<NameRef>().TakeWhile(name => !ReferenceEquals(name, written.Name)).Select(name => name.Name).ToList();
        var owner = TypeOf(path[0].Sym);
        foreach (var step in names) owner = owner == null ? null : MemberType(owner, step);

        var members = owner == null ? [] : MembersOf(owner, written.Name.Name);
        return members.Count > 0 ? members : [new PathTarget(snapshot.Origin(path[0].Sym), string.Concat(names.Select(name => name + ".")) + written.Name.Name)];
    }

    private IEnumerable<NameTarget> Imported(AnalysisResult file, ImportStmt import, NameRef name)
    {
        var targets = new List<NameTarget>();
        if (snapshot.Resolved(import) is { } module && ExportsOf(module).TryGetValue(name.Name, out var exported))
        {
            targets.Add(TargetOf(exported));
        }

        var isAliased = import.Specifiers.Any(specifier => ReferenceEquals(specifier.Name, name) && specifier.Alias != null);
        if (!isAliased) targets.AddRange(Bound(new WrittenName(name, WrittenRole.Declaration, import)));
        return targets;
    }

    /// <summary>
    /// What the key <paramref name="name"/> of <paramref name="table"/> stands for: the field of its
    /// type, and the one read through the variable that starts out as the table when the type of the
    /// variable does not have it, as in <c>local options: any = { size = 1 }</c>.
    /// </summary>
    private IEnumerable<NameTarget> KeyOf(AnalysisResult file, TableConstructorExpr table, string name)
    {
        var members = TypeOf(table.Type) is { } type ? MembersOf(type, name) : [];
        if (table.WrittenFor is { } shape) members = MembersOf(shape, name).Concat(members).Distinct().ToList();

        var variables = TableVariables(file);
        if (variables.TryGetValue(table, out var variable) && (members.Count == 0 || TypeOf(variable) is not { } declared || MembersOf(declared, name).Count == 0))
        {
            return members.Append(new PathTarget(variable, name));
        }

        return members.Count > 0 ? members : [new UnknownMemberTarget(name)];
    }

    private Dictionary<Expr, SymID> TableVariables(AnalysisResult file) => _tableVariables.GetOrAdd(file.File, CollectTableVariables);

    private IEnumerable<NameTarget> KnownOrUnknown(Type? type, string name)
    {
        var members = type == null ? [] : MembersOf(type, name);
        return members.Count > 0 ? members : [new UnknownMemberTarget(name)];
    }

    private IEnumerable<NameTarget> Members(Type type, string name, HashSet<Type> visited)
    {
        if (!visited.Add(type)) yield break;

        switch (type)
        {
            case UnionType union:
                foreach (var target in union.Types.SelectMany(member => Members(member, name, visited))) yield return target;
                yield break;
            case TypeParameterType parameter:
                foreach (var bound in parameter.ImplementsBounds.Prepend(parameter.ExtendsBound ?? TypID.Invalid))
                {
                    if (TypeOf(bound) is not { } boundType) continue;
                    foreach (var target in Members(boundType, name, visited)) yield return target;
                }
                yield break;
            case LiteralType literal:
                foreach (var target in Members(literal.BaseType, name, visited)) yield return target;
                yield break;
            case ParameterizedType parameterized:
                foreach (var target in Members(parameterized.Definition, name, visited)) yield return target;
                yield break;
            case EnumTableType table:
                foreach (var target in Members(table.Enum, name, visited)) yield return target;
                yield break;
            case ClassTableType table:
                foreach (var target in Members(table.Class, name, visited).OfType<MemberTarget>()) yield return target;
                yield break;
            case StructType or EnumType when DeclaredMembers(type).Contains(name):
                yield return new MemberTarget(type, name);
                yield break;
            case ClassType or InterfaceType when Lineage(type).FirstOrDefault(owner => DeclaredMembers(owner).Contains(name)) is { } declaring:
                yield return new MemberTarget(declaring, name);
                yield break;
        }

        if ((TypeExtensions.Find(type, name, snapshot.Types, ExtensionMemberKind.Getter) ?? TypeExtensions.Find(type, name, snapshot.Types)) is { } extension)
        {
            yield return new ExtensionTarget(extension);
        }
        else if (Type.MethodLibraryOf(type) is { } library)
        {
            foreach (var target in Members(library, name, visited)) yield return target;
        }
    }

    /// <summary>The type of the member <paramref name="name"/> of <paramref name="type"/>, or null when it has none.</summary>
    private Type? MemberType(Type type, string name)
    {
        return type switch
        {
            StructType structType => structType.Fields.Find(field => field.Name.Name == name)?.Type,
            _ => MemberResolver.FindType(type, name, snapshot.Types),
        };
    }

    /// <summary>
    /// The variable a chain of names such as <c>game.world</c> starts at and the names after it,
    /// or null when the value is not reached that way. The <c>self</c> of
    /// <c>function game.world:update()</c> is <c>game.world</c>, and an imported variable is the
    /// one of the module it comes from.
    /// </summary>
    public (SymID Root, string Prefix)? PathTo(AnalysisResult file, Expr expression)
    {
        return expression switch
        {
            NameExpr { Name.Name: "self" } name when MethodTable(name.Name.Sym) is { } table => table,
            NameExpr name when name.Name.Sym != SymID.Invalid => (snapshot.Origin(name.Name.Sym), ""),
            DotAccessExpr access when ModuleBehind(file, access.Object) is { } module && ExportsOf(module).TryGetValue(access.FieldName.Name, out var exported) =>
                (snapshot.Origin(exported), ""),
            DotAccessExpr access when PathTo(file, access.Object) is { } path => (path.Root, path.Prefix + access.FieldName.Name + "."),
            _ => null,
        };
    }

    private (SymID Root, string Prefix)? MethodTable(SymID self)
    {
        if (!snapshot.TryGetSymbol(self, out var symbol) || !snapshot.TryGetDeclaration(symbol.DeclaringNode, out var node)) return null;
        if (node is not FunctionDecl { MethodName: not null, NamePath: [var root, .. var steps] } || root.Sym == SymID.Invalid) return null;
        return (snapshot.Origin(root.Sym), string.Concat(steps.Select(step => step.Name + ".")));
    }

    /// <summary>The module <paramref name="expression"/> holds, when it is the name of an <c>import * as name</c> or <c>import name</c>.</summary>
    public ResolvedImport? ModuleBehind(AnalysisResult file, Expr expression)
    {
        if (expression is not NameExpr name || !snapshot.TryGetSymbol(name.Name.Sym, out var symbol)) return null;
        if (!snapshot.TryGetDeclaration(symbol.DeclaringNode, out var node) || node is not ImportStmt { Alias: { } alias } import) return null;
        return alias.Name == symbol.Name ? snapshot.Resolved(import) : null;
    }

    private IReadOnlyList<NameRef> DeclarationsOf(SymID id)
    {
        if (!snapshot.TryGetSymbol(id, out var symbol)) return [];
        if (symbol.Kind == SymbolKind.TypeParam) return _typeParameters.Value[symbol.DeclaringNode].Take(1).ToList();
        if (!snapshot.TryGetDeclaration(symbol.DeclaringNode, out var node)) return [];
        if (IsReceiver(symbol, node)) return ReceiverDeclarations(node);
        return NodeFinder.DeclaredName(node, symbol.Name, id) is { } name ? [name] : [];
    }

    /// <summary>
    /// Whether <paramref name="symbol"/> is the <c>self</c> a method declared by <paramref name="declaration"/>
    /// receives without writing it, and not a variable, function or parameter somebody named <c>self</c>.
    /// </summary>
    private static bool IsReceiver(Symbol symbol, Node declaration)
    {
        return symbol.Name == "self" && declaration is not Parameter
            && symbol.Flags.HasFlag(SymbolFlags.Parameter) && !symbol.Flags.HasFlag(SymbolFlags.Local);
    }

    /// <summary>What the implicit <c>self</c> of a method in <paramref name="node"/> is: the type it is declared in, or the table the function belongs to.</summary>
    private IReadOnlyList<NameRef> ReceiverDeclarations(Node node)
    {
        return node switch
        {
            ClassDecl classDecl => [classDecl.Name],
            InterfaceDecl interfaceDecl => [interfaceDecl.Name],
            ExtendDecl extend when TypeOf(extend.TargetType.ResolvedType) is { } target && Definition(target).DeclaredAt is { } declared => [declared],
            FunctionDecl { NamePath: [var root, ..] } => DeclarationsOf(snapshot.Origin(root.Sym)),
            _ => [],
        };
    }

    private IReadOnlyList<NameRef> MemberDeclarations(NameRef? owner, Dictionary<string, NameRef> members, string name)
    {
        if (!members.TryGetValue(name, out var first)) return [];
        if (owner == null || !snapshot.TryGetSymbol(owner.Sym, out var symbol) || !snapshot.TryGetDeclaration(symbol.DeclaringNode, out var node)) return [first];

        var declared = NameWalker.In(node)
            .Where(written => written.Role == WrittenRole.MemberDeclaration && ReferenceEquals(written.Owner, node) && written.Name.Name == name)
            .Select(written => written.Name)
            .ToList();
        return declared.Contains(first) ? declared : declared.Prepend(first).ToList();
    }

    private IReadOnlyList<NameRef> EnumMemberDeclarations(EnumType owner, string name)
    {
        return DeclarationOf(owner) is EnumDecl declaration
            ? declaration.Members.Where(member => member.Name.Name == name).Select(member => member.Name).ToList()
            : [];
    }

    private Type? TypeOf(TypID id) => id != TypID.Invalid && snapshot.Types.GetByID(id, out var type) ? type : null;

    private static TypID KeyedType(object owner)
    {
        return owner switch
        {
            IndexedAccessTypeRef indexed => indexed.Target.ResolvedType,
            GenericTypeRef { Arguments: [ConcreteTypeArgRef target, ..] } => target.Type.ResolvedType,
            _ => TypID.Invalid,
        };
    }

    /// <summary>The label <paramref name="jump"/> goes to: the nearest of that name in the blocks around it.</summary>
    private LabelStmt? LabelBefore(AnalysisResult file, GotoStmt jump)
    {
        var labels = _labels.GetOrAdd(file.File, _ => CollectLabels(file));
        if (!file.Scopes.EnclosingScope(jump.ID, out var scope)) return null;

        while (scope != ScopeID.Invalid)
        {
            if (labels[scope].FirstOrDefault(label => label.Name.Name == jump.LabelName.Name) is { } found) return found;
            if (!file.Scopes.ParentScope(scope, out scope)) break;
        }

        return null;
    }

    private static Dictionary<NameRef, FunctionDecl> CollectTableFunctions(WorkspaceSnapshot snapshot)
    {
        var functions = new Dictionary<NameRef, FunctionDecl>(ReferenceEqualityComparer.Instance);
        foreach (var function in snapshot.Nodes.OfType<FunctionDecl>())
        {
            if ((function.MethodName ?? function.NamePath.Skip(1).LastOrDefault()) is { } name) functions.TryAdd(name, function);
        }

        return functions;
    }

    /// <summary>
    /// The fields of tables without a declared type, by the names that introduce them: those the table
    /// is written with and the functions added to it, or the first assignment to any other field.
    /// </summary>
    private Dictionary<NameTarget, List<NameRef>> CollectTableFields()
    {
        var fields = new Dictionary<NameTarget, List<NameRef>>();
        var assigned = new Dictionary<NameTarget, NameRef>();
        foreach (var file in snapshot.CompiledResults())
        {
            foreach (var written in NameWalker.In(file.Hir))
            {
                var isAssigned = written is { Role: WrittenRole.MemberAccess, Owner: DotAccessExpr access } && file.AssignedExpressions.Contains(access);
                if (!isAssigned && written is not ({ Role: WrittenRole.FunctionPath } or { Role: WrittenRole.TableKey, Owner: TableConstructorExpr })) continue;

                foreach (var field in TargetsOf(file, written).OfType<PathTarget>())
                {
                    if (isAssigned) assigned.TryAdd(field, written.Name);
                    else if (fields.TryGetValue(field, out var names)) names.Add(written.Name);
                    else fields[field] = [written.Name];
                }
            }
        }

        foreach (var (field, name) in assigned) fields.TryAdd(field, [name]);
        return fields;
    }

    /// <summary>The variables of <paramref name="file"/> that start out as a table written in place, by that table.</summary>
    private static Dictionary<Expr, SymID> CollectTableVariables(PreparsedFile file)
    {
        var variables = new Dictionary<Expr, SymID>(ReferenceEqualityComparer.Instance);
        foreach (var local in NodeTree.Index(file.Hir).Values.OfType<LocalDecl>())
        {
            foreach (var (variable, value) in local.Variables.Zip(local.Values).Where(pair => pair.Second is TableConstructorExpr))
            {
                if (variable.Name.Sym != SymID.Invalid) variables[value] = variable.Name.Sym;
            }
        }

        return variables;
    }

    private static ILookup<ScopeID, LabelStmt> CollectLabels(AnalysisResult file)
    {
        return NodeTree.Index(file.Hir).Values.OfType<LabelStmt>()
            .ToLookup(label => file.Scopes.EnclosingScope(label.ID, out var scope) ? scope : ScopeID.Invalid);
    }
}
