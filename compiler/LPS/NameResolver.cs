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
            MemberTarget { Owner: StructType owner } member => owner.Fields
                .Where(field => field.Name.Name == member.Name && !ReferenceEquals(field.Name.Span, Diagnostics.TextSpan.Empty))
                .Select(field => field.Name).ToList(),
            MemberTarget { Owner: EnumType owner } member => EnumMemberDeclarations(owner, member.Name),
            ExtensionTarget extension => [extension.Member.Name],
            UnboundTarget unbound => [unbound.Name],
            _ => [],
        };
    }

    /// <summary>
    /// The names <paramref name="written"/> goes to: the one its symbol is declared under, which for
    /// an import is in the module it comes from, or for a member its declaration in every type the
    /// value may have.
    /// </summary>
    public IReadOnlyList<NameRef> DeclarationsOf(AnalysisResult file, WrittenName written)
    {
        return written.Name.Sym != SymID.Invalid
            ? DeclarationsOf(TargetOf(snapshot.Origin(written.Name.Sym)))
            : TargetsOf(file, written).SelectMany(DeclarationsOf).Distinct<NameRef>(ReferenceEqualityComparer.Instance).ToList();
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
                ExportsOf(module).TryGetValue(access.FieldName.Name, out var exported) ? TypeOf(exported) : type,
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
            { Role: WrittenRole.TableKey or WrittenRole.IndexKey, Owner: TableConstructorExpr table } => TypeOf(table.Type),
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
            return ExportsOf(module).TryGetValue(name, out var exported) ? [TargetOf(exported)] : [new UnknownMemberTarget(name)];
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

    private IEnumerable<NameTarget> KeyOf(AnalysisResult file, TableConstructorExpr table, string name)
    {
        var members = TypeOf(table.Type) is { } type ? MembersOf(type, name) : [];
        if (members.Count > 0) return members;

        var variables = _tableVariables.GetOrAdd(file.File, CollectTableVariables);
        return variables.TryGetValue(table, out var variable) ? [new PathTarget(variable, name)] : [new UnknownMemberTarget(name)];
    }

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
    private (SymID Root, string Prefix)? PathTo(AnalysisResult file, Expr expression)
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
        if (!snapshot.TryGetSymbol(id, out var symbol) || !snapshot.TryGetDeclaration(symbol.DeclaringNode, out var node)) return [];
        if (symbol.Name == "self" && node is not Parameter) return ReceiverDeclarations(node);
        return NodeFinder.DeclaredName(node, symbol.Name) is { } name ? [name] : [];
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
