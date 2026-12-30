using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.RegularExpressions;
using Nebra.Diagnostics;
using Nebra.IR;
using Nebra.Runtime;
using Nebra.Syntax;

namespace Nebra.Compiler.Annotations;

/// <summary>What is wrong with the table an annotation returned, in words for its author.</summary>
public sealed class AnnotationResultException(string message) : Exception(message);

/// <summary>
/// Turns a part of the program tree into the plain tables an annotation works on, which
/// <see cref="NebraRuntime"/> hands to Lua, and reads back what the annotation returns.
///
/// Every node and every member of a declaration is a table with a field <c>__kind</c>, the name of
/// its class, and one field for each of its properties. Names, spans, enums, primitives and lists
/// are written directly. What has no form in Lua, such as a documentation comment, is a handle
/// <c>{ __opaque = n }</c> that stands for the original as long as it is returned untouched.
/// </summary>
public sealed partial class IRLuaCodec
{
    private const string KindField = "__kind";
    private const string IdField = "__id";
    private const string SpanField = "__span";
    private const string OpaqueField = "__opaque";

    private readonly List<object> _opaque = [];
    private readonly HashSet<string> _writtenNames = new(StringComparer.Ordinal);
    private readonly HashSet<ulong> _freeIds = [];

    /// <summary>State later passes keep on the tree, which is no part of the source, and second views of another property.</summary>
    private static readonly HashSet<string> SkippedProperties =
    [
        nameof(Node.ID),
        nameof(Node.Span),
        "Type",
        nameof(Expr.HeldType),
        "Sym",
        "Overloads",
        "OverloadName",
        "SetterOverloadName",
        "CallsResolvedOverload",
        "Extension",
        "IsRange",
        "UsesIndexOperator",
        "RunsOverRange",
        "ResolvedType",
        "JoinsText",
        "CallsOperatorDirectly",
        nameof(MatchPattern.Comparison),
        "IsUnresolved",
        "EnumMember",
        "Enum",
        "CallbackPosition",
        "CalleeHasVarargs",
        "CallsIteratorMethod",
        "ChecksIteratorAtRuntime",
        nameof(ExtensionMethodNode.LuaName),
        nameof(ExtensionMethodNode.Signature),
        nameof(ExtensionMethodNode.DeclaringFile),
        nameof(ExtensionMethodNode.DeclaringModule),
        nameof(ExtensionMethodNode.IsGlobal),
        nameof(ClassDecl.Constructor),
        nameof(TryStmt.Blocks),
        nameof(GenericForStmt.Joined),
    ];

    /// <summary>The parts of nodes that are no nodes themselves and are written like them, without an id.</summary>
    private static readonly HashSet<System.Type> HelperTypes =
    [
        typeof(ClassFieldNode),
        typeof(ClassMethodNode),
        typeof(ClassConstructorNode),
        typeof(ClassAccessorNode),
        typeof(ExtensionMethodNode),
        typeof(InterfaceFieldNode),
        typeof(InterfaceMethodNode),
        typeof(EnumMember),
        typeof(AnnotationArg),
        typeof(AttribVar),
        typeof(ImportSpecifier),
        typeof(ElseIfClause),
        typeof(TableField),
        typeof(StructTypeField),
        typeof(MatchPattern),
        typeof(MatchArm),
        typeof(MatchExprArm),
        typeof(InterpTextPart),
        typeof(InterpExprPart),
    ];

    #region Encoding

    /// <summary>The table for a node or a member of a declaration.</summary>
    public Dictionary<string, object?> Encode(object part)
    {
        var table = new Dictionary<string, object?> { [KindField] = part.GetType().Name };
        if (part is Node node)
        {
            _freeIds.Add(node.ID.Value);
            table[IdField] = (long)node.ID.Value;
        }

        if (part.GetType().GetProperty(nameof(Node.Span))?.GetValue(part) is TextSpan span) table[SpanField] = EncodeSpan(span);
        foreach (var property in PropertiesOf(part.GetType())) table[KeyOf(property.Name)] = EncodeValue(property.GetValue(part));
        return table;
    }

    private object? EncodeValue(object? value) => value switch
    {
        string text => LuaString.ToLua(text),
        null or bool or int or long or double or float => value,
        Enum constant => constant.ToString(),
        NameRef name => EncodeName(name),
        TextSpan span => EncodeSpan(span),
        IList list => list.Cast<object?>().Select(item => EncodeValue(item) ?? "").ToList(),
        Node => Encode(value),
        _ when HelperTypes.Contains(value.GetType()) => Encode(value),
        _ => Handle(value),
    };

    private Dictionary<string, object?> EncodeName(NameRef name)
    {
        _writtenNames.Add(name.Name);
        return new Dictionary<string, object?> { ["name"] = name.Name, ["span"] = EncodeSpan(name.Span) };
    }

    private Dictionary<string, object?> Handle(object value)
    {
        _opaque.Add(value);
        return new Dictionary<string, object?> { [OpaqueField] = (long)(_opaque.Count - 1) };
    }

    private static List<object?> EncodeSpan(TextSpan span) => [(long)span.StartLn, (long)span.StartCol, (long)span.EndLn, (long)span.EndCol];

    #endregion

    #region Decoding

    /// <summary>
    /// The nodes or members an annotation returned: the one part, those of a list, or none for an
    /// empty table. A part without a place of its own gets the <paramref name="span"/>.
    /// </summary>
    /// <exception cref="AnnotationResultException">The table is none of these, or has a part that is no <typeparamref name="T"/>.</exception>
    public List<T> Decode<T>(object? value, IDAlloc<NodeID> allocator, TextSpan span) where T : class
    {
        List<object?> parts = value switch
        {
            List<object?> list => list,
            Dictionary<string, object?> { Count: 0 } => [],
            Dictionary<string, object?> table when table.ContainsKey(KindField) || table.ContainsKey(OpaqueField) => [table],
            Dictionary<string, object?> => throw new AnnotationResultException("`apply` returned a table that is neither a node nor a list of nodes"),
            null => throw new AnnotationResultException("`apply` returned nothing; it returns the target, or an empty table to remove it"),
            _ => throw new AnnotationResultException($"`apply` returned a {TypeOf(value)} instead of a node"),
        };

        return parts.Select(part => (T)DecodePart(part, typeof(T), "what `apply` returned", allocator, span)).ToList();
    }

    /// <summary>Builds the part a table describes and checks that it is one <paramref name="place"/> can hold.</summary>
    private object DecodePart(object? value, System.Type expected, string place, IDAlloc<NodeID> allocator, TextSpan span)
    {
        if (value is not Dictionary<string, object?> table) throw new AnnotationResultException($"{place} has to be {Describe(expected)}, but is a {TypeOf(value)}");

        var part = IsHandle(table, out var original) ? original : Build(table, KindOf(table, expected, place), allocator, span);
        return expected.IsInstanceOfType(part) ? part : throw new AnnotationResultException($"{place} has to be {Describe(expected)}, but is a {part.GetType().Name}");
    }

    /// <summary>The class of the part. A table without a kind is the only one <paramref name="expected"/> allows, as in <c>{ kind = "Named", ... }</c> for the field of a table.</summary>
    private static System.Type KindOf(Dictionary<string, object?> table, System.Type expected, string place)
    {
        if (!table.TryGetValue(KindField, out var kind) || kind == null)
            return expected.IsAbstract ? throw new AnnotationResultException($"{place} is a table without a `{KindField}`") : expected;

        return PartTypes.GetValueOrDefault(kind as string ?? "") ?? throw new AnnotationResultException($"there is no node of the kind `{kind}`");
    }

    private object Build(Dictionary<string, object?> table, System.Type type, IDAlloc<NodeID> allocator, TextSpan fallback)
    {
        var span = DecodeSpan(table.GetValueOrDefault(SpanField) ?? (typeof(Node).IsAssignableFrom(type) ? null : table.GetValueOrDefault("span")), fallback) ?? fallback;
        var constructor = Constructors.GetOrAdd(type, FindConstructor);
        var arguments = new object?[constructor.Parameters.Length];
        for (var index = 0; index < arguments.Length; index++)
        {
            var parameter = constructor.Parameters[index];
            arguments[index] = parameter switch
            {
                { Type: var nodeId } when nodeId == typeof(NodeID) => DecodeId(table, allocator),
                { Type: var textSpan } when textSpan == typeof(TextSpan) => span,
                _ => DecodeProperty(table, type, parameter, allocator, span),
            };
        }

        ReturnFromBody(type, constructor.Parameters, arguments);
        var part = constructor.Method.Invoke(arguments);
        foreach (var property in constructor.Properties)
        {
            if (table.ContainsKey(property.Key)) property.Property!.SetValue(part, DecodeProperty(table, type, property, allocator, span));
        }

        return part;
    }

    /// <summary>
    /// Every node has an id of its own. One the annotation received keeps its id, a new one and
    /// the copy of one get another.
    /// </summary>
    private NodeID DecodeId(Dictionary<string, object?> table, IDAlloc<NodeID> allocator) =>
        table.GetValueOrDefault(IdField) is long id && _freeIds.Remove((ulong)id) ? new NodeID((ulong)id) : allocator.Next();

    private object? DecodeProperty(Dictionary<string, object?> table, System.Type owner, Member member, IDAlloc<NodeID> allocator, TextSpan span)
    {
        var place = $"`{member.Key}` of a {owner.Name}";
        var value = table.GetValueOrDefault(member.Key);
        if (value != null) return DecodeValue(value, member.Type, place, allocator, span);

        if (member.Default is { } missing) return missing;
        if (IsList(member.Type) && !member.IsNullable) return Activator.CreateInstance(member.Type);
        if (member.Type.IsValueType) return Nullable.GetUnderlyingType(member.Type) == null ? Activator.CreateInstance(member.Type) : null;
        return member.IsNullable ? null : throw new AnnotationResultException($"{place} is missing");
    }

    private object? DecodeValue(object? value, System.Type type, string place, IDAlloc<NodeID> allocator, TextSpan span)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (value is Dictionary<string, object?> handle && IsHandle(handle, out var original))
            return type.IsInstanceOfType(original) ? original : throw new AnnotationResultException($"{place} cannot hold a {original.GetType().Name}");

        if (type == typeof(NameRef)) return DecodeName(value, place, span);
        if (IsPart(type)) return DecodePart(value, type, place, allocator, span);
        if (type == typeof(TextSpan)) return DecodeSpan(value, span) ?? span;
        if (IsList(type)) return DecodeList(value, type, place, allocator, span);
        if (type == typeof(string)) return value as string ?? (value is byte[] bytes ? SourceEncoding.DecodeText(bytes) : null) ?? (value is long or double or bool ? LuaText(value) : throw Mismatch(place, "a string", value));
        if (type == typeof(bool)) return value is bool ? value : throw Mismatch(place, "true or false", value);
        if (type == typeof(int)) return value is long whole ? (int)whole : throw Mismatch(place, "a whole number", value);
        if (type.IsEnum)
            return value is string text && Enum.TryParse(type, text, ignoreCase: true, out var constant) ? constant : throw new AnnotationResultException($"{place} has to be one of {string.Join(", ", Enum.GetNames(type))}");

        throw new AnnotationResultException($"{place} cannot be written by an annotation");
    }

    private object DecodeList(object? value, System.Type type, string place, IDAlloc<NodeID> allocator, TextSpan span)
    {
        var list = (IList)Activator.CreateInstance(type)!;
        if (value is Dictionary<string, object?> { Count: 0 }) return list;
        if (value is not List<object?> items) throw Mismatch(place, "a list", value);

        var itemType = type.GetGenericArguments()[0];
        for (var index = 0; index < items.Count; index++) list.Add(items[index] is "" ? null : DecodeValue(items[index], itemType, $"entry {index + 1} in {place}", allocator, span));

        if (list is List<Stmt> statements && statements.FindIndex(statement => statement is ReturnStmt) is var position and >= 0 && position < statements.Count - 1)
            throw new AnnotationResultException($"{place} has code after a `return`");
        return list;
    }

    /// <summary>A function keeps the <c>return</c> it ends with apart from its body, wherever the annotation wrote it.</summary>
    private static void ReturnFromBody(System.Type type, Member[] parameters, object?[] arguments)
    {
        var body = Array.FindIndex(parameters, parameter => parameter.Key == "body");
        var result = Array.FindIndex(parameters, parameter => parameter.Key == "returnStmt");
        if (body < 0 || result < 0 || arguments[body] is not List<Stmt> statements || statements.LastOrDefault() is not ReturnStmt last) return;
        if (arguments[result] != null) throw new AnnotationResultException($"a {type.Name} has a `return` both in its `body` and as `returnStmt`");

        statements.RemoveAt(statements.Count - 1);
        arguments[result] = last;
    }

    private NameRef DecodeName(object? value, string place, TextSpan span)
    {
        var (text, written) = value switch
        {
            string plain => (plain, span),
            Dictionary<string, object?> table => (table.GetValueOrDefault("name") as string, DecodeSpan(table.GetValueOrDefault("span"), span) ?? span),
            _ => throw Mismatch(place, "a name", value),
        };

        if (text == null) throw new AnnotationResultException($"{place} is missing");
        return _writtenNames.Contains(text) || Identifier().IsMatch(text) ? new NameRef(text, written) : throw new AnnotationResultException($"{place} cannot be `{text}`, which is no name");
    }

    /// <summary>A place in the source. Lua is not told the file, which is the one of <paramref name="fallback"/>.</summary>
    private static TextSpan? DecodeSpan(object? value, TextSpan fallback)
    {
        return value is List<object?> { Count: 4 } list && list.All(item => item is long)
            ? new TextSpan(fallback.File, (int)(long)list[0]!, (int)(long)list[1]!, (int)(long)list[2]!, (int)(long)list[3]!)
            : null;
    }

    private bool IsHandle(Dictionary<string, object?> table, out object original)
    {
        original = this;
        if (!table.TryGetValue(OpaqueField, out var index)) return false;

        original = index is long position && position >= 0 && position < _opaque.Count ? _opaque[(int)position] : throw new AnnotationResultException($"`{OpaqueField}` names no part of the target");
        return true;
    }

    private static AnnotationResultException Mismatch(string place, string expected, object? value) => new($"{place} has to be {expected}, but is a {TypeOf(value)}");

    private static string TypeOf(object? value) => value is byte[] ? "string that is no UTF-8 text" : AnnotationArguments.LuaTypeOf(value);

    private static string LuaText(object value) => value is bool flag ? flag ? "true" : "false" : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!;

    private static string Describe(System.Type type)
    {
        if (type == typeof(Expr)) return "an expression";
        if (type == typeof(Stmt)) return "a statement";
        return $"a {type.Name}";
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex Identifier();

    #endregion

    #region Properties

    /// <summary>A constructor parameter or a settable property, with the field it is written to.</summary>
    private sealed record Member(string Key, System.Type Type, bool IsNullable, object? Default = null, PropertyInfo? Property = null);

    private sealed record PartConstructor(ConstructorInfo Method, Member[] Parameters, Member[] Properties);

    /// <summary>Every part an annotation can receive and build, by the name of its kind.</summary>
    public static IReadOnlyDictionary<string, System.Type> PartTypes { get; } = typeof(Node).Assembly.GetTypes()
        .Where(type => !type.IsAbstract && (typeof(Node).IsAssignableFrom(type) || HelperTypes.Contains(type)))
        .ToDictionary(type => type.Name);

    private static readonly ConcurrentDictionary<System.Type, PropertyInfo[]> Properties = new();
    private static readonly ConcurrentDictionary<System.Type, PartConstructor> Constructors = new();

    private static bool IsPart(System.Type type) => typeof(Node).IsAssignableFrom(type) || HelperTypes.Contains(type) || type == typeof(InterpStringPart);

    private static bool IsList(System.Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>);

    private static PropertyInfo[] PropertiesOf(System.Type type) => Properties.GetOrAdd(type, static key =>
        key.GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(property => !IsSkipped(property)).ToArray());

    /// <summary><c>Type</c> is skipped only as the inferred type of an expression; the type a type argument names is part of the source.</summary>
    private static bool IsSkipped(PropertyInfo property) =>
        typeof(IR.Type).IsAssignableFrom(property.PropertyType) || SkippedProperties.Contains(property.Name) && (property.Name != "Type" || !typeof(Node).IsAssignableFrom(property.PropertyType));

    private static PartConstructor FindConstructor(System.Type type)
    {
        var nullability = new NullabilityInfoContext();
        var constructor = LargestConstructor(type);
        var parameters = constructor.GetParameters()
            .Select(parameter => new Member(KeyOf(parameter.Name!), parameter.ParameterType, IsNullable(nullability.Create(parameter)), parameter.HasDefaultValue ? parameter.DefaultValue : null))
            .ToArray();
        var keys = parameters.Select(parameter => parameter.Key).ToHashSet();
        var properties = PropertiesOf(type)
            .Where(property => property.CanWrite && !keys.Contains(KeyOf(property.Name)))
            .Select(property => new Member(KeyOf(property.Name), property.PropertyType, IsNullable(nullability.Create(property)), Property: property))
            .ToArray();
        return new PartConstructor(constructor, parameters, properties);
    }

    private static bool IsNullable(NullabilityInfo info) => info.WriteState != NullabilityState.NotNull;

    private static ConstructorInfo LargestConstructor(System.Type type) => type.GetConstructors().MaxBy(constructor => constructor.GetParameters().Length)!;

    private static string KeyOf(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    #endregion
}
