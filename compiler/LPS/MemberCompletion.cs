using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using NebraSymbolKind = Nebra.IR.SymbolKind;
using NebraType = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>
/// The members that can be written after a value, following the rules the compiler checks an access
/// by: a class name gives its static members and an instance the others, a <c>:</c> gives methods,
/// and private and protected members show up only where they can be used.
/// </summary>
public sealed class MemberCompletion
{
    private readonly AnalysisResult _result;
    private readonly ClassType? _currentClass;
    private readonly bool _isMethodCall;
    private readonly bool _isTypeName;
    private readonly bool _isAssigned;

    private MemberCompletion(AnalysisResult result, ClassType? currentClass, bool isMethodCall, bool isTypeName = false, bool isAssigned = false)
    {
        _result = result;
        _currentClass = currentClass;
        _isMethodCall = isMethodCall;
        _isTypeName = isTypeName;
        _isAssigned = isAssigned;
    }

    /// <summary>
    /// The members that fit in place of <paramref name="member"/>, a name after a <c>.</c>, <c>?.</c>
    /// or <c>:</c>; also the ones that can only be written to when it <paramref name="isAssigned"/>.
    /// </summary>
    public static List<CompletionItem> Items(AnalysisResult result, WrittenName member, bool isAssigned)
    {
        var names = result.Snapshot.Names;
        var receiver = member.Owner switch
        {
            DotAccessExpr access => access.Object,
            MethodCallExpr call => call.Object,
            _ => null,
        };
        if (receiver == null) return [];
        if (names.ModuleBehind(result, receiver) is { } module) return ModuleItems(result, module);
        if (names.ReceiverOf(result, member) is not { } type) return [];

        var currentClass = ClassAround(result, member.Name.Span.StartLn, member.Name.Span.StartCol);
        var completion = new MemberCompletion(result, currentClass, member.Owner is MethodCallExpr, names.IsTypeName(result, receiver), isAssigned);
        return completion.MembersOf(type).DistinctBy(item => item.Label).ToList();
    }

    /// <summary>
    /// The members of <c>self</c> in the class <paramref name="classType"/>, each with the
    /// <c>self</c> before it, for a place where no value is written yet.
    /// </summary>
    public static IEnumerable<CompletionItem> ItemsOfSelf(AnalysisResult result, ClassType classType)
    {
        var values = new MemberCompletion(result, classType, false).MembersOf(classType).Where(item => item.Kind != CompletionItemKind.Method);
        var methods = new MemberCompletion(result, classType, true).MembersOf(classType);
        return values.Select(item => WithReceiver(item, "self."))
            .Concat(methods.Select(item => WithReceiver(item, "self:")))
            .DistinctBy(item => item.Label);
    }

    /// <summary>The class whose declaration is around the one-based position, the innermost one when classes nest.</summary>
    public static ClassType? ClassAround(AnalysisResult result, int line, int col)
    {
        var enclosing = NodeTree.Index(result.Hir).Values
            .OfType<ClassDecl>()
            .Where(declaration => SourceRegions.Contains(declaration.Span, line, col))
            .MinBy(declaration => (declaration.Span.EndLn - declaration.Span.StartLn, declaration.Span.EndCol - declaration.Span.StartCol));
        return enclosing == null ? null : result.Snapshot.Names.TypeOf(enclosing.Name.Sym) as ClassType;
    }

    private static CompletionItem WithReceiver(CompletionItem item, string receiver)
    {
        return item with { Label = receiver + item.Label, InsertText = null, SortText = "0_" + item.Label };
    }

    private static List<CompletionItem> ModuleItems(AnalysisResult result, Nebra.Compiler.ResolvedImport module)
    {
        var items = new List<CompletionItem>();
        foreach (var (name, id) in result.Snapshot.Names.ExportsOf(module))
        {
            if (!result.Snapshot.TryGetSymbol(id, out var symbol)) continue;
            items.Add(new CompletionItem
            {
                Label = name,
                Kind = AutoImportCompletion.KindOf(symbol.Kind),
                Detail = NebraProject.FormatType(result.Types, symbol.Type)
            });
        }

        return items;
    }

    private IEnumerable<CompletionItem> MembersOf(NebraType type)
    {
        return type switch
        {
            UnionType union => WithExtensionsOf(union, MembersOfAll(union)),
            LiteralType literal => WithExtensionsOf(literal, MembersOf(literal.BaseType)),
            KeyOfType => MembersOf(_result.Types.PrimString),
            ParameterizedType parameterized => MembersOf(parameterized.Definition),
            TypeParameterType parameter when BoundOf(parameter) is { } bound => MembersOf(bound),
            ClassType classType when _isTypeName => _isMethodCall ? [] : StaticMembers(classType),
            ClassType classType => InstanceMembers(classType).Concat(Extensions(classType)),
            InterfaceType interfaceType => _isTypeName ? [] : InterfaceMembers(NebraType.BaseInterfacesOf(interfaceType).Prepend(interfaceType)).Concat(Extensions(interfaceType)),
            EnumType enumType when _isTypeName => _isMethodCall ? [] : enumType.Members.Select(member => EnumMember(enumType, member)),
            EnumTableType table => _isMethodCall ? [] : table.Enum.Members.Select(member => EnumMember(table.Enum, member)),
            StructType structType => Fields(structType).Concat(Extensions(structType)),
            _ => Extensions(type),
        };
    }

    /// <summary><paramref name="members"/> and what extensions add that name <paramref name="type"/> itself, such as <c>extend "left" | "right"</c>.</summary>
    private IEnumerable<CompletionItem> WithExtensionsOf(NebraType type, IEnumerable<CompletionItem> members) => Extensions(type).Concat(members).DistinctBy(item => item.Label);

    /// <summary>What every type of the union has, <c>nil</c> aside.</summary>
    private IEnumerable<CompletionItem> MembersOfAll(UnionType union)
    {
        var lists = union.Types.Where(member => member.Kind != TypeKind.PrimitiveNil).Select(member => MembersOf(member).ToList()).ToList();
        return lists.Count == 0 ? [] : lists[0].Where(item => lists.Skip(1).All(list => list.Exists(other => other.Label == item.Label)));
    }

    private NebraType? BoundOf(TypeParameterType parameter)
    {
        var bound = parameter.ExtendsBound ?? parameter.ImplementsBounds.FirstOrDefault(TypID.Invalid);
        return _result.Types.GetByID(bound, out var type) ? type : null;
    }

    private IEnumerable<CompletionItem> StaticMembers(ClassType classType)
    {
        foreach (var current in BasesOf(classType))
        {
            foreach (var name in StaticFields(current).Where(name => current.InstanceFields.ContainsKey(name) && IsAccessible(classType, name)))
            {
                yield return Item(name, CompletionItemKind.Field, current.InstanceFields[name].Type);
            }

            foreach (var (name, method) in current.StaticMethods.Where(entry => IsNamed(entry.Key) && IsAccessible(classType, entry.Key)))
            {
                yield return Item(name, CompletionItemKind.Method, method);
            }
        }
    }

    private IEnumerable<CompletionItem> InstanceMembers(ClassType classType)
    {
        foreach (var current in BasesOf(classType))
        {
            var statics = StaticFields(current);
            foreach (var (name, field) in current.InstanceFields.Where(entry => !_isMethodCall && !statics.Contains(entry.Key) && IsAccessible(classType, entry.Key)))
            {
                yield return Item(name, CompletionItemKind.Field, field.Type);
            }

            foreach (var (name, method) in current.Methods.Where(entry => IsNamed(entry.Key) && IsAccessible(classType, entry.Key)))
            {
                yield return Method(name, method);
            }

            foreach (var (name, getter) in current.Getters.Where(entry => !_isMethodCall && IsAccessible(classType, entry.Key)))
            {
                yield return Item(name, CompletionItemKind.Property, getter.ReturnType);
            }

            foreach (var (name, setter) in current.Setters.Where(entry => _isAssigned && !_isMethodCall && IsAccessible(classType, entry.Key)))
            {
                yield return Item(name, CompletionItemKind.Property, setter.ParamTypes.Count > 0 ? setter.ParamTypes[^1] : _result.Types.PrimAny);
            }
        }

        foreach (var item in InterfaceMembers(NebraType.ImplementedInterfaces(classType))) yield return item;
    }

    private IEnumerable<CompletionItem> InterfaceMembers(IEnumerable<InterfaceType> interfaces)
    {
        foreach (var current in interfaces)
        {
            foreach (var (name, field) in current.Fields.Where(_ => !_isMethodCall))
            {
                yield return Item(name, CompletionItemKind.Field, field.Type);
            }

            foreach (var (name, method) in current.Methods.Where(entry => IsNamed(entry.Key)))
            {
                yield return current.MethodNodes.TryGetValue(name, out var node) && !node.IsMethod ? Item(name, CompletionItemKind.Method, method) : Method(name, method);
            }
        }
    }

    private IEnumerable<CompletionItem> Fields(StructType structType)
    {
        return structType.Fields
            .Where(field => !field.IsMeta && (!_isMethodCall || field.Type is FunctionType { ParamNames: ["self", ..] }))
            .Select(field => Item(field.Name.Name, field.Type is FunctionType ? CompletionItemKind.Method : CompletionItemKind.Field, field.Type));
    }

    private IEnumerable<CompletionItem> Extensions(NebraType type)
    {
        var extensions = TypeExtensions.Of(type, _result.Types).Where(member => member.Signature != null).DistinctBy(member => (member.Kind, member.Name.Name)).ToList();
        foreach (var method in extensions.Where(member => member.Kind == ExtensionMemberKind.Method && IsNamed(member.Name.Name)))
        {
            yield return Method(method.Name.Name, method.Signature!, "(extension) ");
        }

        foreach (var (name, method) in NebraType.LibraryMethodsOf(type))
        {
            yield return Method(name, method.WithoutReceiver());
        }

        if (_isMethodCall) yield break;

        foreach (var getter in extensions.Where(member => member.Kind == ExtensionMemberKind.Getter))
        {
            yield return Item(getter.Name.Name, CompletionItemKind.Property, getter.Signature!.ReturnType, "(extension) ");
        }
    }

    /// <summary>
    /// A method called with <c>:</c>. After a <c>.</c> it can only be read as a function, so it is
    /// written there without the parentheses of a call.
    /// </summary>
    private CompletionItem Method(string name, FunctionType method, string prefix = "")
    {
        var item = Item(name, CompletionItemKind.Method, method, prefix);
        return _isMethodCall ? item : item with { InsertText = name };
    }

    private CompletionItem Item(string name, CompletionItemKind kind, NebraType type, string prefix = "")
    {
        return new CompletionItem { Label = name, Kind = kind, Detail = prefix + NebraProject.FormatType(_result.Types, type) };
    }

    private static CompletionItem EnumMember(EnumType enumType, EnumType.Member member)
    {
        return new CompletionItem
        {
            Label = member.Name,
            Kind = CompletionItemKind.EnumMember,
            Detail = member.Value != null ? $"{enumType.Name}.{member.Name} = {member.Value}" : $"{enumType.Name}.{member.Name}"
        };
    }

    /// <summary>
    /// Whether the member <paramref name="name"/> of <paramref name="classType"/> can be used here: a
    /// private one inside the class that declares it, a protected one also inside of its subclasses.
    /// </summary>
    private bool IsAccessible(ClassType classType, string name)
    {
        if (BasesOf(classType).FirstOrDefault(current => current.PrivateMembers.Contains(name)) is { } owner)
        {
            return _currentClass?.Definition == owner.Definition;
        }

        return BasesOf(classType).FirstOrDefault(current => current.ProtectedMembers.Contains(name)) is not { } declaring
            || _currentClass != null && BasesOf(_currentClass).Any(current => current.Definition == declaring.Definition);
    }

    private HashSet<string> StaticFields(ClassType classType)
    {
        return _result.Snapshot.Names.DeclarationOf(classType) is ClassDecl declaration
            ? declaration.Fields.Where(field => field.IsStatic).Select(field => field.Name.Name).ToHashSet(StringComparer.Ordinal)
            : [];
    }

    private static IEnumerable<ClassType> BasesOf(ClassType classType)
    {
        for (var current = classType; current != null; current = current.BaseClass) yield return current;
    }

    /// <summary>Whether a method can be called by its name; the ones behind operators cannot.</summary>
    private static bool IsNamed(string name) => !name.StartsWith("__", StringComparison.Ordinal);
}
