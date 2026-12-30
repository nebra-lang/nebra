using System.ComponentModel;
using Nebra.Configuration;

namespace Nebra.IR;

/// <summary>
/// The kind of a type. This is used to distinguish different types in the type system, such as primitive types, table
/// types, function types, etc.
/// </summary>
public enum TypeKind
{
    [Description("nil")]
    PrimitiveNil,
    [Description("any")]
    PrimitiveAny,
    [Description("number")]
    PrimitiveNumber,
    [Description("boolean")]
    PrimitiveBool,
    [Description("string")]
    PrimitiveString,
    [Description("function")]
    PrimitiveFunction,
    [Description("thread")]
    PrimitiveThread,
    [Description("userdata")]
    PrimitiveUserdata,
    [Description("never")]
    PrimitiveNever,
    TableArray,
    TableMap,
    Tuple,
    Union,
    Struct,
    Function,
    Enum,
    Class,
    ClassTable,
    Interface,
    TypeParameter,
    Parameterized,
    Variadic,
    Predicate,
    Literal,
    KeyOf,
    IndexedAccess,
    Utility,
    /// <summary>
    /// A type written by its name, as a type reference carries it before the name is resolved:
    /// it may still turn out to be a class, an interface, an enum or an alias.
    /// </summary>
    Named,
}

/// <summary>
/// A type predicate carried by a guard function's signature: <c>param is TargetType</c>.
/// The function returns a boolean at runtime; where the call appears as an <c>if</c> condition,
/// the argument bound to <see cref="ParamName"/> is narrowed to <see cref="TargetType"/>.
/// </summary>
public sealed record TypePredicate(string ParamName, Type TargetType);

/// <summary>
/// Represents a type in the type system. A type is a set of values that share common properties and operations. 
/// </summary>
public class Type(TypeKind kind)
{
    /// <summary>
    /// The type ID. This is a unique identifier for the type.
    /// </summary>
    public TypID ID { get; set; } = TypID.Invalid;
    
    /// <summary>
    /// The type kind. This is used to distinguish different types in the type system, such as primitive types, table types, function types, etc.
    /// </summary>
    public TypeKind Kind { get; } = kind;

    /// <summary>
    /// The members <c>extend</c> blocks naming this type add to it, in the order they are declared.
    /// <see cref="TypeExtensions"/> finds those that apply to a value.
    /// </summary>
    public List<ExtensionMethodNode> Extensions { get; } = [];

    /// <summary>
    /// The library whose functions every value of this type has as methods, as strings have those of
    /// <c>string</c>; <c>null</c> for all other types. A function takes the value as its first argument.
    /// </summary>
    public Type? MethodLibrary { get; set; }

    /// <summary>
    /// The stable reflection id (<c>package::Name</c>) for a named type (class/interface/enum),
    /// assigned once at type creation using its defining package's namespace. Both the metadata
    /// emission and cross-references read this so ids stay consistent across files and packages.
    /// </summary>
    public string? ReflectionId { get; set; }

    /// <summary>
    /// Whether another class, interface or enum of the build has the name of this one, so generated
    /// code tells the two apart by their <see cref="ReflectionId"/>. A type of a library keeps what
    /// the library's own build used.
    /// </summary>
    public bool SharesName { get; set; }

    /// <summary>
    /// The name an interface is recorded under on the classes implementing it: its
    /// <see cref="ReflectionId"/>, or its plain name when it describes code Nebra did not compile.
    /// </summary>
    public string? RuntimeName { get; set; }

    /// <summary>
    /// The name a class, interface or enum was declared under, carrying its span and file; null
    /// for every other type. Lets tooling go from a type to its declaration.
    /// </summary>
    public NameRef? DeclaredAt { get; set; }

    /// <summary>
    /// The key of <paramref name="type"/> as part of a larger key, in parentheses when it is a
    /// union or a function, which would otherwise run into the surrounding key: the optional
    /// function <c>(() -&gt; number) | nil</c> must not read like <c>() -&gt; number | nil</c>, a
    /// function returning an optional number.
    /// </summary>
    protected static string GroupedKey(Type type) => Grouped(type, type.Key.Value);

    /// <summary>
    /// <paramref name="name"/> followed by its type arguments, or parameters, such as
    /// <c>Box&lt;number&gt;</c>, rendered with <paramref name="format"/>; the bare name without any.
    /// </summary>
    public static string WithTypeArguments(string name, IReadOnlyList<Type> arguments, Func<Type, string> format) =>
        arguments.Count == 0 ? name : $"{name}<{string.Join(", ", arguments.Select(format))}>";

    /// <summary>
    /// The name of a field as it is written in a type: as it is when it is a name, quoted when it
    /// is a key such as <c>"user:login"</c>.
    /// </summary>
    public static string FieldLabel(string name) =>
        System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]*$") ? name : LiteralValue.Of(name).Text;

    /// <summary>
    /// The rendering of the types only Nebra's checker knows, literal, <c>keyof</c>, indexed access
    /// and wildcard types, with <paramref name="format"/> for the types inside them; <c>null</c> for any other type.
    /// </summary>
    public static string? FormatComputed(Type type, Func<Type, string> format)
    {
        return type switch
        {
            LiteralType literal => literal.Value.Text,
            SupertypeOf wildcard => "? super " + format(wildcard.Bound),
            KeyOfType keyOf => "keyof " + GroupedComputed(keyOf.Target, format(keyOf.Target)),
            IndexedAccessType indexed => GroupedComputed(indexed.Target, format(indexed.Target)) + "[" + format(indexed.Index) + "]",
            UtilityType utility => utility.Keys == null
                ? $"{utility.Utility}<{format(utility.Target)}>"
                : $"{utility.Utility}<{format(utility.Target)}, {format(utility.Keys)}>",
            _ => null,
        };
    }

    private static string GroupedComputed(Type type, string text) =>
        type is UnionType or FunctionType or KeyOfType ? $"({text})" : text;

    /// <summary>
    /// <paramref name="text"/>, the rendering of <paramref name="type"/>, in parentheses when it is
    /// a union or a function and stands inside another union, an array or a variadic, so the
    /// rendering reads back as the same type.
    /// </summary>
    public static string Grouped(Type type, string text) =>
        type is UnionType or FunctionType ? $"({text})" : text;

    /// <summary>
    /// Whether <paramref name="type"/> extends or implements something that was not found, anywhere above it. That is reported
    /// where it is written, and which members come from there is unknown.
    /// </summary>
    public static bool HasUnknownParent(Type? type) => type switch
    {
        ClassType classType => ParentsOf(classType).Any(parent => parent.Definition.ExtendsUnknown) || ImplementedInterfaces(classType).Any(contract => contract.Definition.ExtendsUnknown),
        InterfaceType contract => BaseInterfacesOf(contract).Prepend(contract).Any(parent => parent.Definition.ExtendsUnknown),
        _ => false,
    };

    private static IEnumerable<ClassType> ParentsOf(ClassType classType)
    {
        for (var current = classType; current != null; current = current.BaseClass) yield return current;
    }

    /// <summary>
    /// Enumerates every interface visible on <paramref name="classType"/>: the ones it
    /// implements itself, the ones its base classes implement, and every interface those extend,
    /// transitively. Each interface is yielded once, nearest declaration first. Shared by member
    /// lookup, extension resolution and the language server.
    /// </summary>
    public static IEnumerable<InterfaceType> ImplementedInterfaces(ClassType classType)
    {
        var seen = new HashSet<InterfaceType>();
        for (var cur = classType; cur != null; cur = cur.BaseClass)
        {
            foreach (var iface in cur.Interfaces)
            {
                if (seen.Add(iface))
                {
                    yield return iface;
                }

                foreach (var baseInterface in BaseInterfacesOf(iface))
                {
                    if (seen.Add(baseInterface))
                    {
                        yield return baseInterface;
                    }
                }
            }
        }
    }

    /// <summary>
    /// The names of the fields of a struct, class or interface, inherited ones included, in the
    /// order they are declared; <c>null</c> for any other type. The class itself has the static ones.
    /// </summary>
    public static List<string>? FieldNamesOf(Type shape)
    {
        IEnumerable<string>? names = shape switch
        {
            StructType structType => structType.Fields.Where(field => !field.IsMeta).Select(field => field.Name.Name),
            InterfaceType interfaceType => BaseInterfacesOf(interfaceType).Reverse().Append(interfaceType).SelectMany(candidate => candidate.Fields.Keys),
            ClassType classType => ClassChain(classType).Reverse().SelectMany(candidate => candidate.InstanceFields.Keys),
            ClassTableType { Class: var named } => ClassChain(named).Reverse().SelectMany(candidate => candidate.InstanceFields.Keys.Where(candidate.StaticFields.Contains)),
            _ => null,
        };
        return names?.Distinct().ToList();
    }

    /// <summary>
    /// The names among <see cref="FieldNamesOf"/> that every piece of code may use: those <c>keyof</c> and the utility
    /// types see, without the <c>local</c> and <c>protected</c> fields of a class.
    /// </summary>
    public static List<string>? PublicFieldNamesOf(Type shape)
    {
        var names = FieldNamesOf(shape);
        return ClassOf(shape) is { } classType
            ? names?.Where(name => !ClassChain(classType).Any(candidate => candidate.PrivateMembers.Contains(name) || candidate.ProtectedMembers.Contains(name))).ToList()
            : names;
    }

    /// <summary>
    /// The functions values of <paramref name="type"/> have as methods because a library declares
    /// them, by name; see <see cref="MethodLibrary"/>.
    /// </summary>
    public static IEnumerable<KeyValuePair<string, FunctionType>> LibraryMethodsOf(Type type) => MethodLibraryOf(type) switch
    {
        InterfaceType library => library.Methods,
        StructType library => library.Fields.Where(field => field.Type is FunctionType)
            .Select(field => KeyValuePair.Create(field.Name.Name, (FunctionType)field.Type)),
        _ => [],
    };

    /// <summary>The library with the methods of the values of <paramref name="type"/>, a string literal or enum included.</summary>
    public static Type? MethodLibraryOf(Type type) => type switch
    {
        LiteralType literal => literal.BaseType.MethodLibrary,
        EnumType enumeration => enumeration.BaseType.MethodLibrary,
        _ => type.MethodLibrary,
    };

    /// <summary>The type of the field <paramref name="name"/> of a struct, class or interface, inherited ones included.</summary>
    public static Type? FieldTypeOf(Type shape, string name)
    {
        return shape switch
        {
            StructType structType => structType.Fields.FirstOrDefault(field => !field.IsMeta && field.Name.Name == name)?.Type,
            ClassType classType => ClassChain(classType).Select(candidate => candidate.InstanceFields.GetValueOrDefault(name)?.Type).FirstOrDefault(type => type != null),
            ClassTableType { Class: var named } => ClassChain(named).FirstOrDefault(candidate => candidate.StaticFields.Contains(name))?.InstanceFields.GetValueOrDefault(name)?.Type,
            InterfaceType interfaceType => BaseInterfacesOf(interfaceType).Prepend(interfaceType)
                .Select(candidate => candidate.Fields.GetValueOrDefault(name)?.Type)
                .FirstOrDefault(type => type != null),
            _ => null,
        };
    }

    /// <summary>
    /// What a table holds, as it is shown to people, with <paramref name="format"/> for the types inside:
    /// <c>top: number</c> for a field and <c>[number]: string</c> for list elements beside its fields.
    /// </summary>
    public static IEnumerable<string> EntriesOf(StructType table, Func<Type, string> format)
    {
        var fields = table.Fields.Select(field => $"{(field.IsMeta ? "meta " : "")}{FieldLabel(field.Name.Name)}: {format(field.Type)}");
        return table.ElementType == null ? fields : fields.Append($"[{(table.ElementType.Kind == TypeKind.PrimitiveAny ? "any" : "number")}]: {format(table.ElementType)}");
    }

    /// <summary>The type of the elements of a list, or of those a table holds beside its fields; <c>null</c> for any other type.</summary>
    public static Type? ElementTypeOf(Type type) => type switch
    {
        TableArrayType list => list.ElementType,
        StructType table => table.ElementType,
        _ => null,
    };

    /// <summary>The class <paramref name="type"/> is about: that of an object, or the class itself. <c>null</c> for any other type.</summary>
    public static ClassType? ClassOf(Type? type) => type is ClassTableType table ? table.Class : type as ClassType;

    /// <summary><paramref name="classType"/> and the classes it extends, nearest first.</summary>
    public static IEnumerable<ClassType> ClassChainOf(ClassType classType) => ClassChain(classType);

    private static IEnumerable<ClassType> ClassChain(ClassType classType)
    {
        for (var current = classType; current != null; current = current.BaseClass)
        {
            yield return current;
        }
    }

    /// <summary>
    /// Enumerates the interfaces <paramref name="iface"/> extends, transitively. Each one is
    /// yielded once; <paramref name="iface"/> itself is not part of the result.
    /// </summary>
    public static IEnumerable<InterfaceType> BaseInterfacesOf(InterfaceType iface)
    {
        var seen = new HashSet<InterfaceType>();
        var stack = new Stack<InterfaceType>(iface.BaseInterfaces);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (!seen.Add(cur)) continue;
            yield return cur;
            foreach (var bb in cur.BaseInterfaces) stack.Push(bb);
        }
    }

    /// <summary>
    /// The type key. This is a string representation of the type, and is used to identify the type in the type table.
    /// </summary>
    public TypeKey Key => field ??= Shortened(GenerateNewKey());

    /// <summary>
    /// The length from which on a key is replaced by its hash. The key of a type holds those of its
    /// parts, so one made of the same parts over and over would double in length with every level.
    /// </summary>
    private const int MaxKeyLength = 2048;

    private TypeKey Shortened(TypeKey key) => key.Value.Length <= MaxKeyLength
        ? key
        : $"{Kind}#{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key.Value)))}";

    /// <summary>How deep types inside of types are written out in messages and in the editor; <c>...</c> stands for deeper ones.</summary>
    public const int MaxShownDepth = 8;

    /// <summary>The length a type written out in messages and in the editor has at most, unless a single level of it is longer.</summary>
    private const int MaxShownLength = 1000;

    /// <summary>
    /// A type written by <paramref name="write"/>, which is given how deep types inside of types are written out:
    /// as deep as it stays readable, since a type made of the same parts over and over doubles in length with every level.
    /// </summary>
    public static string Shown(Func<int, string> write)
    {
        var shown = write(1);
        for (var depth = 2; depth <= MaxShownDepth && shown.Contains("..."); depth++)
        {
            var deeper = write(depth);
            if (deeper.Length > MaxShownLength) break;
            shown = deeper;
        }

        return shown;
    }

    /// <summary>
    /// How many types are written to spell this one out, each as often as it occurs, up to
    /// <see cref="int.MaxValue"/>. It is known once per type, as types share their parts.
    /// </summary>
    public int WrittenParts => _writtenParts ??= (int)Math.Min(int.MaxValue, 1 + PartsOf(this).Sum(part => (long)part.WrittenParts));

    private int? _writtenParts;

    private static IEnumerable<Type> PartsOf(Type type) => type switch
    {
        UnionType union => union.Types,
        TableArrayType list => [list.ElementType],
        TableMapType map => [map.KeyType, map.ValueType],
        TupleType tuple => tuple.Fields.Select(entry => entry.Type),
        VariadicType variadic => [variadic.ElementType],
        StructType structure => structure.Fields.Select(entry => entry.Type).Append(structure.ElementType).OfType<Type>(),
        FunctionType function => function.ParamTypes.Append(function.VarargType).Append(function.ReturnType).OfType<Type>(),
        ClassType classType => classType.TypeArguments,
        InterfaceType interfaceType => interfaceType.TypeArguments,
        _ => [],
    };

    /// <summary>Whether a type parameter is part of this type. It is known once per type, as types share their parts.</summary>
    public bool ContainsTypeParameter => _containsTypeParameter ??= this switch
    {
        TypeParameterType => true,
        UnionType union => union.Types.Any(member => member.ContainsTypeParameter),
        TableArrayType list => list.ElementType.ContainsTypeParameter,
        TableMapType map => map.KeyType.ContainsTypeParameter || map.ValueType.ContainsTypeParameter,
        TupleType tuple => tuple.Fields.Any(entry => entry.Type.ContainsTypeParameter),
        VariadicType variadic => variadic.ElementType.ContainsTypeParameter,
        StructType structure => structure.ElementType is { ContainsTypeParameter: true } || structure.Fields.Any(entry => entry.Type.ContainsTypeParameter),
        SupertypeOf wildcard => wildcard.Bound.ContainsTypeParameter,
        FunctionType function => function.ParamTypes.Any(parameter => parameter.ContainsTypeParameter)
            || function.VarargType is { ContainsTypeParameter: true } || function.ReturnType.ContainsTypeParameter,
        ClassType classType => classType.TypeArguments.Any(argument => argument.ContainsTypeParameter),
        InterfaceType interfaceType => interfaceType.TypeArguments.Any(argument => argument.ContainsTypeParameter),
        KeyOfType keyOf => keyOf.Target.ContainsTypeParameter,
        UtilityType utility => utility.Target.ContainsTypeParameter || utility.Keys is { ContainsTypeParameter: true },
        IndexedAccessType indexed => indexed.Target.ContainsTypeParameter || indexed.Index.ContainsTypeParameter,
        _ => false,
    };

    private bool? _containsTypeParameter;

    /// <summary>
    /// The key without the files the types in it come from, the same on every machine, for the
    /// names of generated Lua.
    /// </summary>
    public string PortableKey => System.Text.RegularExpressions.Regex.Replace(Key.Value, "@[^<>,]*", "");

    /// <summary>
    /// Generates a new type key based on the type and its information.
    /// </summary>
    protected virtual TypeKey GenerateNewKey()
    {
        return Kind.ToString();
    }
    
    public static implicit operator TypeKey(Type type) => type.Key;
    public static implicit operator TypID(Type type) => type.ID;
}

/// <summary>
/// Represents a table array type, which is a type of table that maps integer keys to values of a certain type. This is
/// used to represent arrays in the IR, where the keys are the indices of the array and the values are the elements of
/// the array. The element type of the table array type can be any type in the type system, including primitive types,
/// other table types, function types, etc.
/// </summary>
public sealed class TableArrayType(Type elementType) : Type(TypeKind.TableArray)
{
    /// <summary>
    /// The element type of the table array type. This is the type of the values that are mapped by the integer keys in
    /// the table array type.
    /// </summary>
    public Type ElementType { get; } = elementType;

    protected override TypeKey GenerateNewKey()
    {
        return $"{GroupedKey(ElementType)}[]";
    }
}

/// <summary>
/// Represents a variadic type <c>...T</c> — zero or more values of <see cref="ElementType"/>.
/// Only meaningful as a function return type (or the trailing element of a tuple return type):
/// it models Lua's multiple-return-value tail so a signature can say "returns any number of T".
/// A variadic return may legitimately yield zero values, so it is exempt from the missing-return
/// check, and it collapses to <see cref="ElementType"/> when bound to a single value.
/// </summary>
public sealed class VariadicType(Type elementType) : Type(TypeKind.Variadic)
{
    /// <summary>The type of each value in the variadic tail.</summary>
    public Type ElementType { get; } = elementType;

    protected override TypeKey GenerateNewKey()
    {
        return $"...{GroupedKey(ElementType)}";
    }
}

/// <summary>
/// Represents a table map type, which is a type of table that maps keys of a certain type to values of another type.
/// This is used to represent maps in the IR, where the keys can be of any type in the type system, and the values can
/// also be of any type in the type system. The key type and the value type of the table map type can be any types in
/// the type system, including primitive types, other table types, function types, etc.
/// </summary>
public sealed class TableMapType(Type keyType, Type valueType) : Type(TypeKind.TableMap)
{
    /// <summary>
    /// The key type of the table map type. This is the type of the keys that are mapped to the values in the table map type.
    /// </summary>
    public Type KeyType { get; } = keyType;
    
    /// <summary>
    /// The value type of the table map type. This is the type of the values that are mapped by the keys in the table map type.
    /// </summary>
    public Type ValueType { get; } = valueType;

    /// <summary>Whether this is <c>table</c>, a table of which nothing else is known.</summary>
    public bool IsTable => KeyType.Kind == TypeKind.PrimitiveAny && ValueType.Kind == TypeKind.PrimitiveAny;

    protected override TypeKey GenerateNewKey()
    {
        return $"map<{KeyType.Key}, {ValueType.Key}>";
    }
}

/// <summary>
/// Represents a tuple type, which is a type that represents a fixed-size collection of values of different types. Each
/// value in the tuple is called a field, and each field has a name (which can be null for unnamed fields) and a type.
/// The fields of the tuple type can be of any types in the type system, including primitive types, other table types,
/// function types, etc. The tuple type is used to represent tuples in the IR, where the fields of the tuple correspond
/// to the elements of the tuple.
/// </summary>
public sealed class TupleType(IEnumerable<TupleType.Field> fields) : Type(TypeKind.Tuple)
{
    /// <summary>
    /// The fields of the tuple type. Each field has a name (which can be null for unnamed fields) and a type.
    /// </summary>
    public List<Field> Fields { get; } = fields.ToList();

    protected override TypeKey GenerateNewKey()
    {
        var fieldKeys = Fields.Select(f => f.ToString());
        return $"tuple<{string.Join(",", fieldKeys)}>";
    }
    
    /// <summary>
    /// Represents a field in a tuple type.
    /// </summary>
    public sealed class Field(NameRef? name, Type type)
    {
        /// <summary>
        /// The name of the field. Can be null for unnamed fields, such as in a tuple type. For named fields, this is the actual name of the field, such as "x", "y", "z", etc.
        /// </summary>
        public NameRef? Name { get; } = name;
        /// <summary>
        /// The type of the field.
        /// </summary>
        public Type Type { get; } = type;
        
        /// <summary>
        /// Creates a new field with the specified type and no name. This is used for unnamed fields, such as in a tuple type.
        /// </summary>
        public Field(Type type) : this(null, type)
        {
        }
        
        public override string ToString()
        {
            return Name is null ? Type.Key.Value : $"{Name.Name}: {Type.Key.Value}";
        }
    }
}

public sealed class UnionType(IEnumerable<Type> types) : Type(TypeKind.Union)
{
    public List<Type> Types { get; } = ConvertTypes(types);

    protected override TypeKey GenerateNewKey()
    {
        return string.Join(" | ", Types.Select(GroupedKey));
    }

    /// <summary>
    /// Flattens nested unions, drops duplicates, and drops <c>never</c> members: <c>never</c> is the
    /// empty set of values, so <c>T | never</c> is just <c>T</c>. A union of nothing but <c>never</c>
    /// stays <c>never</c> so the key never degenerates to the empty string.
    /// </summary>
    private static List<Type> ConvertTypes(IEnumerable<Type> types)
    {
        var result = new List<Type>();
        var never = default(Type);
        foreach (var t in types)
        {
            if (t is UnionType ut)
            {                
                foreach (var member in ut.Types)
                {
                    if (member.Kind == TypeKind.PrimitiveNever)
                    {
                        never ??= member;
                        continue;
                    }

                    if (result.All(existing => existing.Key != member.Key))
                    {
                        result.Add(member);
                    }
                }
            }
            else
            {
                if (t.Kind == TypeKind.PrimitiveNever)
                {
                    never ??= t;
                    continue;
                }

                if (result.All(existing => existing.Key != t.Key))
                {
                    result.Add(t);
                }
            }
        }
        
        if (result.Count == 0 && never != null) result.Add(never);
        return result;
    }
}

public class StructType(IEnumerable<StructType.Field> fields, Type? elementType = null) : Type(TypeKind.Struct)
{
    public List<Field> Fields { get; } = fields.ToList();

    /// <summary>
    /// The type of the list elements a table holds beside its fields, as <c>local stack = { top = 0 }</c>
    /// does with <c>stack[1] = "a"</c> further down; <c>null</c> for one with fields only.
    /// </summary>
    public Type? ElementType { get; } = elementType;

    /// <summary>This type with <paramref name="fields"/> as its fields.</summary>
    public StructType With(IEnumerable<Field> fields) => new(fields, ElementType);

    protected override TypeKey GenerateNewKey()
    {
        var fieldKeys = Fields.Select(f => f.ToString());
        return $"struct<{string.Join(",", ElementType == null ? fieldKeys : fieldKeys.Append($"[]:{ElementType.Key.Value}"))}>";
    }
    
    /// <summary>
    /// A field of a table. One that <paramref name="isAdded"/> later by the file that creates the table is
    /// missing in the tables that replace it.
    /// </summary>
    public sealed class Field(NameRef name, Type type, bool isMeta = false, bool isAdded = false)
    {
        public NameRef Name { get; } = name;
        public Type Type { get; } = type;
        public bool IsMeta { get; } = isMeta;
        public bool IsAdded { get; } = isAdded;

        /// <summary>This field with a value of <paramref name="type"/>.</summary>
        public Field With(Type type) => new(Name, type, IsMeta, IsAdded);

        public override string ToString()
        {
            return $"{(IsMeta ? "meta " : IsAdded ? "added " : "")}{Name.Name}:{Type.Key.Value}";
        }
    }
}

public sealed class FunctionType : Type
{
    public List<Type> ParamTypes { get; }
    public List<string> ParamNames { get; }
    public Type ReturnType { get; }
    public bool IsVararg { get; }
    public Type? VarargType { get; }
    public List<int> DefaultParams { get; }
    public bool IsAsync { get; }
    public int CallbackParamIndex { get; set; } = -1;

    /// <summary>
    /// Non-null when this is a guard function whose signature is a type predicate
    /// (<c>param is Type</c>). The runtime <see cref="ReturnType"/> stays <c>boolean</c>; this
    /// drives call-site narrowing. Set before the type is interned so it is part of the key.
    /// </summary>
    public TypePredicate? Predicate { get; set; }

    /// <summary>
    /// The functions this one stands for, when it is the value of an overloaded name: it takes the
    /// arguments of any of them. Its own signature is that of the first. Empty for a single function.
    /// </summary>
    public IReadOnlyList<FunctionType> Overloads { get; private init; } = [];

    /// <summary>
    /// The type parameters the function declares itself, such as <c>T</c> of <c>function first&lt;T&gt;(items: T[]): T</c>.
    /// Every call fills them in anew. One of the class or function around it is not among them.
    /// </summary>
    public IReadOnlyList<TypeParameterType> TypeParams { get; init; } = [];

    /// <summary>The number of arguments a call passes at least: those up to the last parameter that cannot be left out.</summary>
    public int MinParamCount => Enumerable.Range(0, ParamTypes.Count).LastOrDefault(index => !DefaultParams.Contains(index), -1) + 1;

    public FunctionType(IEnumerable<Tuple<string, Type>> paramTypes, Type returnType, bool isVararg = false, Type? varargType = null, List<int>? defaultParams = null, bool isAsync = false) : base(TypeKind.Function)
    {
        var @params = paramTypes.ToList();
        ParamTypes = @params.Select(p => p.Item2).ToList();
        ParamNames = @params.Select(p => p.Item1).ToList();
        ReturnType = returnType;
        IsVararg = isVararg;
        VarargType = varargType;
        DefaultParams = AddImplicitTrailingNullableDefaults(ParamTypes, defaultParams);
        IsAsync = isAsync;
    }

    public FunctionType(IEnumerable<Type> paramTypes, Type returnType, bool isVararg = false, Type? varargType = null, List<int>? defaultParams = null, bool isAsync = false) : base(TypeKind.Function)
    {
        ParamTypes = paramTypes.ToList();
        ParamNames = [];
        for (var i = 0; i < ParamTypes.Count; i++)
        {
            ParamNames.Add($"arg{i}");
        }
        ReturnType = returnType;
        IsVararg = isVararg;
        VarargType = varargType;
        DefaultParams = AddImplicitTrailingNullableDefaults(ParamTypes, defaultParams);
        IsAsync = isAsync;
    }

    public FunctionType(IEnumerable<Type> paramTypes, List<string> paramNames, Type returnType, bool isVarargs, Type? varargType, List<int>? defaultParams, bool isAsync = false) : base(TypeKind.Function)
    {
        ParamTypes = paramTypes.ToList();
        ParamNames = paramNames;
        ReturnType = returnType;
        IsVararg = isVarargs;
        VarargType = varargType;
        DefaultParams = AddImplicitTrailingNullableDefaults(ParamTypes, defaultParams);
        IsAsync = isAsync;
    }

    /// <summary>
    /// The name the parameter <paramref name="index"/> is written with, or null where only its type
    /// is, as in <c>(string) -&gt; number</c>, and <see cref="ParamNames"/> has a made-up one.
    /// </summary>
    public string? WrittenParamName(int index) => ParamNames.ElementAtOrDefault(index) is { Length: > 0 } name && name != "arg" + index ? name : null;

    /// <summary>This function as a method whose receiver is passed as the first argument, which a call does not write.</summary>
    public FunctionType WithoutReceiver() => With(ParamTypes.Skip(1), ParamNames.Skip(1), ReturnType, VarargType,
        DefaultParams.Where(index => index > 0).Select(index => index - 1), Predicate);

    /// <summary>This function with other parameters and another result, and the same otherwise.</summary>
    public FunctionType With(IEnumerable<Type> paramTypes, IEnumerable<string> paramNames, Type returnType, Type? varargType, IEnumerable<int> defaultParams, TypePredicate? predicate) =>
        new(paramTypes, paramNames.ToList(), returnType, IsVararg, varargType, defaultParams.ToList(), IsAsync)
        {
            Predicate = predicate,
            TypeParams = TypeParams,
        };

    /// <summary>This function as one declaring <paramref name="typeParams"/>, which its signature names.</summary>
    public FunctionType Declaring(IEnumerable<TypeParameterType> typeParams) => new(ParamTypes, ParamNames, ReturnType, IsVararg, VarargType, DefaultParams, IsAsync)
    {
        Predicate = Predicate,
        TypeParams = typeParams.ToList(),
    };

    /// <summary>The function the overloaded name of <paramref name="overloads"/> stands for as a value.</summary>
    public static FunctionType Overloaded(IReadOnlyList<FunctionType> overloads)
    {
        var first = overloads[0];
        return new FunctionType(first.ParamTypes, first.ParamNames, first.ReturnType, first.IsVararg, first.VarargType, first.DefaultParams, first.IsAsync)
        {
            Overloads = overloads,
            Predicate = first.Predicate,
            TypeParams = first.TypeParams,
        };
    }

    /// <summary>
    /// Auto-extends the explicit <paramref name="defaults"/> list with the
    /// indices of every <em>trailing</em> nullable parameter so callers can
    /// elide them at the call site. With this, a signature like
    /// <c>(a: number, b: number?, c: number?)</c> accepts 1, 2, or 3 args
    /// without requiring the author to spell out <c>= nil</c>. Stops at the
    /// first param walking from the end that is neither nullable nor has a
    /// default, matching how TypeScript's <c>?</c> works.
    /// </summary>
    private static List<int> AddImplicitTrailingNullableDefaults(List<Type> paramTypes, List<int>? defaults)
    {
        var result = defaults != null ? new List<int>(defaults) : [];
        for (var i = paramTypes.Count - 1; i >= 0; i--)
        {
            if (result.Contains(i)) continue;
            if (!IsNullableParamType(paramTypes[i])) break;
            result.Add(i);
        }
        return result;
    }

    private static bool IsNullableParamType(Type t)
    {
        if (t.Kind == TypeKind.PrimitiveNil) return true;
        if (t is UnionType u)
        {
            foreach (var m in u.Types)
                if (m.Kind == TypeKind.PrimitiveNil) return true;
        }
        return false;
    }

    protected override TypeKey GenerateNewKey()
    {
        if (Overloads.Count > 0) return string.Join(" & ", Overloads.Select(GroupedKey));

        var prefix = IsAsync ? "async " : "";
        if (TypeParams.Count > 0) prefix += $"<{string.Join(", ", TypeParams.Select(typeParam => typeParam.Key.Value))}>";
        var parameters = new List<string>();
        for (var i = 0; i < ParamTypes.Count; i++)
        {
            var pType = ParamTypes[i].Key.Value;
            var pName = ParamNames[i];
            if (DefaultParams.Contains(i))
                pType += " = ...";
            parameters.Add($"{pName}: {pType}");
        }

        // Encode the variadic tail explicitly so signatures that only differ
        // by their vararg get distinct keys (e.g. `() -> T` vs `(...:T) -> T`).
        if (IsVararg)
        {
            var vaType = VarargType?.Key.Value ?? "any";
            parameters.Add($"...: {vaType}");
        }

        var ret = Predicate != null
            ? $"{Predicate.ParamName} is {Predicate.TargetType.Key}"
            : ReturnType.Key.Value;
        return $"{prefix}({string.Join(", ", parameters)}) -> {ret}";
    }
}

public sealed class EnumType(string name, IEnumerable<EnumType.Member> members, Type baseType) : Type(TypeKind.Enum)
{
    public string Name { get; } = name;

    /// <summary>The file that compiles this enum; <c>null</c> for a declaration. Keeps enums of one name in different files apart.</summary>
    public string? Origin { get; init; }

    public List<Member> Members { get; } = members.ToList();
    public Type BaseType { get; } = baseType;

    /// <summary>
    /// Declared for an enum defined elsewhere, with values the declaration leaves out, so a member is
    /// reached through the enum's table rather than its value.
    /// </summary>
    public bool IsDeclared { get; set; }

    /// <summary>The type of the table with the members, once <see cref="TypeTable.TableOf"/> was asked for it.</summary>
    public EnumTableType? Table { get; set; }

    protected override TypeKey GenerateNewKey()
    {
        return Origin == null ? $"enum<{Name}>" : $"enum<{Name}@{Origin}>";
    }

    public sealed class Member(string name, object? value)
    {
        public string Name { get; } = name;
        public object? Value { get; } = value;
    }
}

/// <summary>
/// The type of the name of an enum: the table holding its members, while <see cref="EnumType"/> is
/// that of a value of the enum.
/// </summary>
public sealed class EnumTableType(EnumType enumeration)
    : StructType(enumeration.Members.Select(member => new Field(new NameRef(member.Name, Diagnostics.TextSpan.Empty), enumeration)))
{
    public EnumType Enum { get; } = enumeration;

    protected override TypeKey GenerateNewKey() => $"table<{Enum.Key.Value}>";
}

public sealed class ClassType(
    string name,
    ClassType? baseClass,
    List<InterfaceType> interfaces,
    bool isAbstract = false
) : Type(TypeKind.Class)
{
    public string Name { get; } = name;

    /// <summary>
    /// The file that compiles this class; <c>null</c> for a declaration, which describes a global
    /// the host provides. Classes of one name in different files are different types.
    /// </summary>
    public string? Origin { get; init; }

    public ClassType? BaseClass { get; set; } = baseClass;

    private string QualifiedName => Origin == null ? Name : $"{Name}@{Origin}";
    public List<InterfaceType> Interfaces { get; } = interfaces;
    public bool IsAbstract { get; } = isAbstract;

    /// <summary>
    /// Whether the Lua of this class is written by Nebra, in this build or in that of the library
    /// whose generated declarations describe it, so it is known how its members are emitted. False
    /// for a class declared for Lua written otherwise.
    /// </summary>
    public bool IsCompiledFromSource { get; set; }

    /// <summary>Declared <c>sealed</c>: no class may extend it.</summary>
    public bool IsSealed { get; set; }

    /// <summary>Whether its base class or an interface it implements was not found.</summary>
    public bool ExtendsUnknown { get; set; }

    /// <summary>
    /// Whether the table of the class has a function constructing an instance it is given, next to
    /// <c>new</c>, which creates one. A class extending this one calls it with an instance of its own.
    /// </summary>
    public bool HasInitializer { get; set; }

    /// <summary>Every constructor is <c>local</c>: instances are created only inside the class itself.</summary>
    public bool HasLocalConstructor { get; set; }

    /// <summary>
    /// The signatures of every constructor the class declares, in declaration order; more than
    /// one are overloads. <see cref="ConstructorType"/> is the first of them.
    /// </summary>
    public List<FunctionType> ConstructorOverloads { get; } = [];

    /// <summary>Where each constructor of <see cref="ConstructorOverloads"/> may be called from, at the same index.</summary>
    public List<Side> ConstructorSides { get; } = [];

    /// <summary>The constructors of <see cref="ConstructorOverloads"/> written <c>local constructor</c>.</summary>
    public HashSet<FunctionType> LocalConstructors { get; } = [];
    /// <summary>The fields of the class, static ones included.</summary>
    public Dictionary<string, StructType.Field> InstanceFields { get; } = new();

    /// <summary>The names among <see cref="InstanceFields"/> that belong to the class instead of its instances.</summary>
    public HashSet<string> StaticFields { get; } = new();
    public Dictionary<string, FunctionType> Methods { get; } = new();
    /// <summary>
    /// The name each member was declared under, keyed by member name. The name carries its span,
    /// file included, so tooling can locate a member's declaration from the type alone.
    /// </summary>
    public Dictionary<string, NameRef> MemberDeclarations { get; } = new();
    public Dictionary<string, FunctionType> StaticMethods { get; } = new();
    public Dictionary<string, FunctionType> Getters { get; } = new();
    public Dictionary<string, FunctionType> Setters { get; } = new();
    public FunctionType? ConstructorType { get; set; }
    public HashSet<string> AbstractMethods { get; } = new();

    /// <summary>The signatures declared <c>abstract</c> for each name in <see cref="AbstractMethods"/>.</summary>
    public Dictionary<string, List<FunctionType>> AbstractOverloads { get; } = new();
    public HashSet<string> ProtectedMembers { get; } = new();

    /// <summary>
    /// Members declared <c>local</c>: reachable only from the methods of this class itself, not
    /// from subclasses and not from outside.
    /// </summary>
    public HashSet<string> PrivateMembers { get; } = new();
    public List<TypeParameterType> TypeParams { get; } = new();

    /// <summary>
    /// The interface default methods this class takes over, which codegen writes on the class
    /// table: those it neither overrides nor inherits an implementation of from a base class. They
    /// follow the overloads the class declares itself in <see cref="MethodOverloads"/> and
    /// <see cref="StaticMethodOverloads"/>.
    /// </summary>
    public List<InheritedDefault> InheritedDefaults { get; } = [];

    /// <summary>
    /// All overloads for each method name (instance + static). Insertion-ordered;
    /// the entry in <see cref="Methods"/>/<see cref="StaticMethods"/> mirrors the
    /// last-inserted overload (the "primary"). Resolution that needs to consider
    /// every candidate (per-side dispatch, arity-based overload picking) walks
    /// this list. The parallel side lists in <see cref="MethodOverloadSides"/> /
    /// <see cref="StaticMethodOverloadSides"/> carry one <see cref="Side"/> per
    /// overload at the same index.
    /// </summary>
    public Dictionary<string, List<FunctionType>> MethodOverloads { get; } = new();
    public Dictionary<string, List<Side>> MethodOverloadSides { get; } = new();
    public Dictionary<string, List<FunctionType>> StaticMethodOverloads { get; } = new();
    public Dictionary<string, List<Side>> StaticMethodOverloadSides { get; } = new();

    /// <summary>The methods declared with <c>override</c>, by their name and their place among the overloads of it.</summary>
    public HashSet<(string Name, bool IsStatic, int Index)> OverridingMethods { get; } = [];

    /// <summary>
    /// The names of the Lua functions holding the overloads of <see cref="MethodOverloads"/>, at the
    /// same index, for every name with several; see <see cref="OverloadNames"/>.
    /// </summary>
    public Dictionary<string, List<string>> MethodOverloadNames { get; } = new();

    /// <summary>The same for <see cref="StaticMethodOverloads"/>.</summary>
    public Dictionary<string, List<string>> StaticMethodOverloadNames { get; } = new();

    /// <summary>
    /// The names under which this class reaches a method it inherits and adds overloads to, where the class
    /// declaring that one has it under its plain name.
    /// </summary>
    public Dictionary<(string Name, bool IsStatic), string> InheritedOverloadNames { get; } = [];

    /// <summary>
    /// The functions finding the best overload of a method for arguments without a type, or <c>null</c> where the one
    /// under its plain name does. Only for the methods whose calls this class sorts out, see <see cref="OverloadNames"/>.
    /// </summary>
    public Dictionary<(string Name, bool IsStatic), string?> OverloadPickers { get; } = [];

    /// <summary>The overloads that run for calls through the interfaces this class implements, which use the plain name of the method.</summary>
    public List<PromisedOverload> PromisedOverloads { get; } = [];

    /// <summary>The names of the Lua functions holding <see cref="ConstructorOverloads"/>, such as <c>new__string</c>, where there are several.</summary>
    public List<string> ConstructorNames { get; } = [];

    /// <summary>
    /// Per-member side masks. Names that match the corresponding member table
    /// (e.g. <see cref="Methods"/>) carry a <see cref="Side"/>; absence in this
    /// dictionary means the member inherits the wildcard <see cref="Side.All"/>.
    /// </summary>
    public Dictionary<string, Side> FieldSides { get; } = new();
    public Dictionary<string, Side> MethodSides { get; } = new();
    public Dictionary<string, Side> StaticMethodSides { get; } = new();
    public Dictionary<string, Side> GetterSides { get; } = new();
    public Dictionary<string, Side> SetterSides { get; } = new();
    /// <summary>
    /// Optional format-string template that overrides how <c>new ClassName(args)</c>
    /// lowers to Lua at codegen. <c>null</c> means the default <c>ClassName.new(args)</c>
    /// shape. Source: a <c>@overrideCtor("...")</c> builtin annotation on the class.
    /// Placeholders: <c>$class</c> → the class identifier, <c>$args</c> → the
    /// comma-separated rendered arguments. Used by external runtimes that expose
    /// classes via a different call convention (e.g. nanos-world's <c>Database(args)</c>
    /// vs Nebra's <c>Database.new(args)</c>).
    /// </summary>
    public string? CtorTemplate { get; set; }

    /// <summary>
    /// Optional template of the Lua expression that creates the table of this class when it
    /// extends a class of the host, such as <c>$base.Inherit($name)</c>. Source: a
    /// <c>@overrideInherit("...")</c> builtin annotation on the class.
    /// </summary>
    public string? InheritTemplate { get; set; }

    /// <summary>The method a host calls for <c>operator []</c>. Source: the <c>index</c> argument of <c>@overrideInherit</c>.</summary>
    public string? IndexHook { get; set; }

    /// <summary>The method a host calls for <c>operator []=</c>. Source: the <c>newindex</c> argument of <c>@overrideInherit</c>.</summary>
    public string? NewIndexHook { get; set; }

    /// <summary>
    /// Optional template of the Lua condition that tests a value against this class and the
    /// classes extending it. Source: a <c>@overrideIs("...")</c> builtin annotation on the class.
    /// </summary>
    public string? IsTemplate { get; set; }

    /// <summary>
    /// The template creating this class: its own, or the one of the nearest declared class it
    /// extends. A template on a class compiled from source names that class alone, so it is
    /// not handed on to the classes extending it. <c>null</c> for an ordinary class.
    /// </summary>
    public string? EffectiveInheritTemplate
    {
        get
        {
            if (InheritTemplate != null) return InheritTemplate;

            for (var current = BaseClass; current != null; current = current.BaseClass)
            {
                if (!current.IsCompiledFromSource && current.InheritTemplate != null) return current.InheritTemplate;
            }

            return null;
        }
    }

    /// <summary>The <see cref="CtorTemplate"/> of this class or of the nearest class it extends that has one.</summary>
    public string? NearestCtorTemplate => Nearest(type => type.CtorTemplate);

    /// <summary>The <see cref="IsTemplate"/> of this class or of the nearest class it extends that has one.</summary>
    public string? NearestIsTemplate => Nearest(type => type.IsTemplate);

    /// <summary>The <see cref="IndexHook"/> of this class or of the nearest class it extends that has one.</summary>
    public string? NearestIndexHook => Nearest(type => type.IndexHook);

    /// <summary>The <see cref="NewIndexHook"/> of this class or of the nearest class it extends that has one.</summary>
    public string? NearestNewIndexHook => Nearest(type => type.NewIndexHook);

    private string? Nearest(Func<ClassType, string?> select)
    {
        for (var current = this; current != null; current = current.BaseClass)
        {
            if (select(current) is { } value) return value;
        }

        return null;
    }

    /// <summary>
    /// The generic class this type instantiates, such as <c>Box</c> for <c>Box&lt;number&gt;</c>;
    /// <c>null</c> for any other class. An instantiation carries the definition's members with its
    /// type arguments substituted, filled in by <see cref="TypeTable.Instantiate(ClassType, List{Type})"/>.
    /// </summary>
    public ClassType? GenericDefinition { get; init; }

    /// <summary>The type arguments of an instantiation, in the order of its definition's type parameters.</summary>
    public List<Type> TypeArguments { get; init; } = [];

    /// <summary>Whether the members of this class are declared, so its instantiations can take them over.</summary>
    public bool MembersDeclared { get; set; }

    /// <summary>The instantiations of this generic class created so far.</summary>
    public List<ClassType> Instantiations { get; } = [];

    /// <summary>The class itself, or the generic class it instantiates.</summary>
    public ClassType Definition => GenericDefinition ?? this;

    /// <summary>The type of the class itself, once <see cref="TypeTable.TableOf(ClassType)"/> was asked for it.</summary>
    public ClassTableType? Table { get; set; }

    /// <summary>The type arguments of an instantiation, or the type parameters of a generic definition, as written after its name.</summary>
    public IReadOnlyList<Type> ShownArguments => GenericDefinition != null ? TypeArguments : TypeParams;

    protected override TypeKey GenerateNewKey()
    {
        return GenericDefinition == null
            ? $"class<{QualifiedName}>"
            : $"class<{QualifiedName}<{string.Join(", ", TypeArguments.Select(argument => argument.Key.Value))}>>";
    }
}

/// <summary>
/// The type of the name of a class: the class itself with its static members, while
/// <see cref="ClassType"/> is that of an instance.
/// </summary>
public sealed class ClassTableType(ClassType classType) : Type(TypeKind.ClassTable)
{
    public ClassType Class { get; } = classType;

    protected override TypeKey GenerateNewKey() => $"table<{Class.Key.Value}>";
}

public sealed class InterfaceType(
    string name,
    List<InterfaceType> baseInterfaces
) : Type(TypeKind.Interface)
{
    public string Name { get; } = name;

    /// <summary>The file that compiles this interface; <c>null</c> for a declaration, which extends the others of its name.</summary>
    public string? Origin { get; init; }

    /// <summary>Written <c>contract</c>: a table with any other field does not fit.</summary>
    public bool IsContract { get; set; }

    /// <summary>Whether an interface it extends was not found.</summary>
    public bool ExtendsUnknown { get; set; }

    /// <summary>
    /// The test <c>@overrideIs</c> gives this interface in place of the one for classes that
    /// implement it. It says nothing about the interfaces extending this one.
    /// </summary>
    public string? IsTemplate { get; set; }

    /// <summary>The rules written on the fields of a contract, by field name.</summary>
    public Dictionary<string, List<Nebra.Compiler.Annotations.ContractRule>> FieldRules { get; init; } = [];

    /// <summary>The rules on field <paramref name="name"/> of this contract and the ones it extends.</summary>
    public IReadOnlyList<Nebra.Compiler.Annotations.ContractRule> RulesOf(string name)
    {
        return BaseInterfacesOf(this).Prepend(this)
            .SelectMany(member => member.FieldRules.GetValueOrDefault(name) ?? [])
            .ToList();
    }


    private string QualifiedName => Origin == null ? Name : $"{Name}@{Origin}";
    public List<InterfaceType> BaseInterfaces { get; } = baseInterfaces;
    public Dictionary<string, StructType.Field> Fields { get; } = new();
    public Dictionary<string, FunctionType> Methods { get; } = new();
    /// <summary>
    /// The name each member was declared under, keyed by member name. The name carries its span,
    /// file included, so tooling can locate a member's declaration from the type alone.
    /// </summary>
    public Dictionary<string, NameRef> MemberDeclarations { get; } = new();
    public List<TypeParameterType> TypeParams { get; } = new();

    /// <summary>Declared with <c>declare type</c>: a type the compiler builds itself, such as <c>Partial&lt;T&gt;</c>.</summary>
    public bool IsIntrinsic { get; init; }

    /// <summary>
    /// Names of methods that carry a default implementation (a body). Implementing classes
    /// inherit these unless they override them, so they are not required to be implemented.
    /// </summary>
    public HashSet<string> DefaultMethods { get; } = new();

    /// <summary>
    /// The AST node for every method, keyed by name (the last overload wins, mirroring
    /// <see cref="Methods"/>). Implementing classes read it to adopt the parameter defaults this
    /// interface promises.
    /// </summary>
    public Dictionary<string, InterfaceMethodNode> MethodNodes { get; } = new();

    /// <summary>The AST node of every overload, in the order of <see cref="MethodOverloads"/>.</summary>
    public Dictionary<string, List<InterfaceMethodNode>> MethodOverloadNodes { get; } = new();

    /// <summary>
    /// Whether the member <paramref name="name"/> is written with <c>function</c>: it receives no
    /// <c>self</c>, is called with a dot, and a class implements it with a static method.
    /// </summary>
    public bool IsFunctionMember(string name) => MethodNodes.TryGetValue(name, out var node) && !node.IsMethod;

    /// <summary>
    /// All overloads per method name; the entry in <see cref="Methods"/> mirrors
    /// the last-inserted overload. See <see cref="ClassType.MethodOverloads"/>
    /// for the rationale.
    /// </summary>
    public Dictionary<string, List<FunctionType>> MethodOverloads { get; } = new();
    public Dictionary<string, List<Side>> MethodOverloadSides { get; } = new();

    /// <summary>Per-member side masks; same convention as <see cref="ClassType"/>.</summary>
    public Dictionary<string, Side> FieldSides { get; } = new();
    public Dictionary<string, Side> MethodSides { get; } = new();

    /// <summary>The generic interface this type instantiates; see <see cref="ClassType.GenericDefinition"/>.</summary>
    public InterfaceType? GenericDefinition { get; init; }

    /// <summary>The type arguments of an instantiation, in the order of its definition's type parameters.</summary>
    public List<Type> TypeArguments { get; init; } = [];

    /// <summary>Whether the members of this interface are declared, so its instantiations can take them over.</summary>
    public bool MembersDeclared { get; set; }

    /// <summary>The instantiations of this generic interface created so far.</summary>
    public List<InterfaceType> Instantiations { get; } = [];

    /// <summary>The interface itself, or the generic interface it instantiates.</summary>
    public InterfaceType Definition => GenericDefinition ?? this;

    /// <summary>The type arguments of an instantiation, or the type parameters of a generic definition, as written after its name.</summary>
    public IReadOnlyList<Type> ShownArguments => GenericDefinition != null ? TypeArguments : TypeParams;

    protected override TypeKey GenerateNewKey()
    {
        if (IsIntrinsic) return $"intrinsic<{Name}>";

        return GenericDefinition == null
            ? $"interface<{QualifiedName}>"
            : $"interface<{QualifiedName}<{string.Join(", ", TypeArguments.Select(argument => argument.Key.Value))}>>";
    }
}

/// <summary>
/// The default method <paramref name="Name"/> a class takes over from <paramref name="Contract"/>,
/// with the signature it has on the class.
/// </summary>
public sealed record InheritedDefault(string Name, InterfaceMethodNode Method, FunctionType Signature, InterfaceType Contract)
{
    /// <summary>Whether the method has no receiver, as one written with <c>function</c>.</summary>
    public bool IsStatic => !Method.IsMethod;
}

/// <summary>
/// Represents a type parameter in a generic declaration (e.g. <c>T</c> in <c>class List&lt;T&gt;</c>).
/// The owner key disambiguates <c>T</c> declared in different scopes so two unrelated generic
/// definitions do not collide in the type table.
/// </summary>
public sealed class TypeParameterType(
    string name,
    string ownerKey,
    int index,
    TypID? extendsBound = null,
    List<TypID>? implementsBounds = null
) : Type(TypeKind.TypeParameter)
{
    public string Name { get; } = name;
    public string OwnerKey { get; } = ownerKey;
    public int Index { get; } = index;
    public TypID? ExtendsBound { get; set; } = extendsBound;
    public List<TypID> ImplementsBounds { get; } = implementsBounds ?? new List<TypID>();

    /// <summary>Whether a function or method declares the type parameter, and not a class or interface.</summary>
    public bool BelongsToFunction { get; set; }

    protected override TypeKey GenerateNewKey()
    {
        return $"T#{OwnerKey}#{Index}#{Name}";
    }
}

/// <summary>
/// A concrete / wildcard argument supplied to a <see cref="ParameterizedType"/>.
/// </summary>
public sealed class TypeArg
{
    public enum ArgKind { Concrete, WildcardUnbounded, WildcardExtends, WildcardSuper }

    public ArgKind Kind { get; }
    public TypID? TypeID { get; }

    private TypeArg(ArgKind kind, TypID? typeID)
    {
        Kind = kind;
        TypeID = typeID;
    }

    public static TypeArg Concrete(TypID id) => new(ArgKind.Concrete, id);
    public static TypeArg Unbounded() => new(ArgKind.WildcardUnbounded, null);
    public static TypeArg Extends(TypID id) => new(ArgKind.WildcardExtends, id);
    public static TypeArg Super(TypID id) => new(ArgKind.WildcardSuper, id);

    public override string ToString()
    {
        return Kind switch
        {
            ArgKind.Concrete => TypeID?.ToString() ?? "?",
            ArgKind.WildcardUnbounded => "?",
            ArgKind.WildcardExtends => $"? extends {TypeID}",
            ArgKind.WildcardSuper => $"? super {TypeID}",
            _ => "?"
        };
    }
}

/// <summary>
/// Represents a generic type instantiation such as <c>List&lt;number&gt;</c>. The <see cref="Definition"/>
/// is the raw generic <see cref="ClassType"/> or <see cref="InterfaceType"/>; <see cref="Args"/> holds the
/// concrete or wildcard arguments. At codegen time this type is erased to <see cref="Definition"/>.
/// </summary>
public sealed class ParameterizedType(Type definition, List<TypeArg> args) : Type(TypeKind.Parameterized)
{
    public Type Definition { get; } = definition;
    public List<TypeArg> Args { get; } = args;

    protected override TypeKey GenerateNewKey()
    {
        return $"{Definition.Key}<{string.Join(",", Args.Select(a => a.ToString()))}>";
    }
}

/// <summary>
/// A literal type such as <c>"user:login"</c>, <c>1</c> or <c>true</c>: the one value it is
/// written as. It fits its <see cref="BaseType"/>, the string, number or boolean type.
/// </summary>
public sealed class LiteralType(LiteralValue value, Type baseType) : Type(TypeKind.Literal)
{
    public LiteralValue Value { get; } = value;

    public Type BaseType { get; } = baseType;

    protected override TypeKey GenerateNewKey() => $"literal<{Value.Text}>";
}

/// <summary>
/// <c>? super T</c> as a type argument: a type every value of <see cref="Bound"/> fits. What is read
/// through it may be anything, so it counts as <c>any</c> there, and what is written has to fit the bound.
/// </summary>
public sealed class SupertypeOf(Type bound) : Type(TypeKind.PrimitiveAny)
{
    public Type Bound { get; } = bound;

    protected override TypeKey GenerateNewKey() => $"super<{Bound.Key}>";
}

/// <summary>
/// <c>keyof T</c>: the names of the fields of <see cref="Target"/>, each as a string literal type.
/// Kept as it is written until <see cref="Target"/> is known, as for a type parameter, and until
/// the members of a class or interface are declared.
/// </summary>
public sealed class KeyOfType(Type target) : Type(TypeKind.KeyOf)
{
    public Type Target { get; } = target;

    protected override TypeKey GenerateNewKey() => $"keyof<{Target.Key}>";
}

/// <summary>
/// <c>T[K]</c>: the type of the field <see cref="Index"/> of <see cref="Target"/>, or the union of
/// the types of several fields for a union of names. Kept as it is written until both are known.
/// </summary>
public sealed class IndexedAccessType(Type target, Type index) : Type(TypeKind.IndexedAccess)
{
    public Type Target { get; } = target;

    public Type Index { get; } = index;

    protected override TypeKey GenerateNewKey() => $"index<{Target.Key},{Index.Key}>";
}

/// <summary>The utility types computed from the fields of a struct, class or interface.</summary>
public enum UtilityKind
{
    /// <summary><c>Partial&lt;T&gt;</c>: every field, made optional.</summary>
    Partial,

    /// <summary><c>Required&lt;T&gt;</c>: every field, without <c>nil</c>.</summary>
    Required,

    /// <summary><c>Pick&lt;T, K&gt;</c>: the fields <c>K</c> names.</summary>
    Pick,

    /// <summary><c>Omit&lt;T, K&gt;</c>: every field but those <c>K</c> names.</summary>
    Omit,
}

/// <summary>
/// A utility type such as <c>Partial&lt;User&gt;</c> or <c>Pick&lt;User, "name"&gt;</c>: a struct
/// type made from the fields of <see cref="Target"/>. Kept as it is written until
/// <see cref="Target"/> and <see cref="Keys"/> are known, as for a type parameter.
/// </summary>
public sealed class UtilityType(UtilityKind utility, Type target, Type? keys) : Type(TypeKind.Utility)
{
    public UtilityKind Utility { get; } = utility;

    public Type Target { get; } = target;

    /// <summary>The field names of <c>Pick</c> and <c>Omit</c>, a string literal type or a union of them.</summary>
    public Type? Keys { get; } = keys;

    protected override TypeKey GenerateNewKey() => Keys == null
        ? $"utility<{Utility},{Target.Key}>"
        : $"utility<{Utility},{Target.Key},{Keys.Key}>";
}

/// <summary>
/// Represents a type table that maps type keys to their corresponding types. This is used to keep track of the types in
/// the IR, and to ensure that the types are unique and do not conflict with each other.
/// </summary>
public sealed partial class TypeTable
{
    /// <summary>
    /// The ID of the primitive nil.
    /// </summary>
    public Type PrimNil { get; }
    
    /// <summary>
    /// The ID of the primitive any.
    /// </summary>
    public Type PrimAny { get; }

    /// <summary>Every type an <c>extend</c> block of the build names, in the order they are first extended.</summary>
    public List<Type> ExtendedTypes { get; } = [];

    
    /// <summary>
    /// The ID of the primitive number.
    /// </summary>
    public Type PrimNumber { get; }
    
    /// <summary>
    /// The ID of the primitive boolean.
    /// </summary>
    public Type PrimBool { get; }
    
    /// <summary>
    /// The ID of the primitive string.
    /// </summary>
    public Type PrimString { get; }

    /// <summary>Canonical "any function" type — the target of <c>extend function</c>.</summary>
    public Type PrimFunction { get; }

    /// <summary>Canonical Lua <c>thread</c> (coroutine) type.</summary>
    public Type PrimThread { get; }

    /// <summary>Canonical Lua <c>userdata</c> type.</summary>
    public Type PrimUserdata { get; }

    /// <summary>
    /// The bottom type <c>never</c>: the type of an expression that never produces a value because
    /// control flow does not come back (<c>error(...)</c>, <c>os.exit(...)</c>). It is assignable to
    /// every type and nothing but itself is assignable to it, and it disappears from unions.
    /// </summary>
    public Type PrimNever { get; }

    private readonly IDAlloc<TypID> _typeAlloc;
    private readonly Dictionary<TypeKey, TypID> _types = new();
    private readonly Dictionary<TypID, Type> _byID = new();

    /// <summary>
    /// Creates a new type table with the specified type ID allocator. The type ID allocator is used to generate unique type IDs for the types in the type table.
    /// </summary>
    public TypeTable(IDAlloc<TypID> typeAlloc)
    {
        _typeAlloc = typeAlloc;
        
        PrimNil = DeclareType(new Type(TypeKind.PrimitiveNil));
        PrimAny = DeclareType(new Type(TypeKind.PrimitiveAny));
        PrimNumber = DeclareType(new Type(TypeKind.PrimitiveNumber));
        PrimBool = DeclareType(new Type(TypeKind.PrimitiveBool));
        PrimString = DeclareType(new Type(TypeKind.PrimitiveString));
        PrimFunction = DeclareType(new Type(TypeKind.PrimitiveFunction));
        PrimThread = DeclareType(new Type(TypeKind.PrimitiveThread));
        PrimUserdata = DeclareType(new Type(TypeKind.PrimitiveUserdata));
        PrimNever = DeclareType(new Type(TypeKind.PrimitiveNever));
    }

    /// <summary>
    /// Declares the specified type in the type table. If the type is already declared in the type table, this method
    /// returns the existing type ID of the type. Otherwise, this method generates a new type ID for the type, adds the
    /// type to the type table, and returns the new type ID.
    /// </summary>
    /// <param name="typ">The type to be declared in the type table.</param>
    /// <returns>The type ID of the declared type. This is a unique identifier for the type, and is used to reference the type from other nodes or from external code.</returns>
    public Type DeclareType(Type typ)
    {
        if (_types.TryGetValue(typ.Key, out var existingID))
        {
            return _byID[existingID];
        }

        var newID = _typeAlloc.Next();
        _types[typ.Key] = newID;
        _byID[newID] = typ;
        typ.ID = newID;
        return typ;
    }
    
    /// <summary>Every type registered in this table.</summary>
    public IEnumerable<Type> All => _byID.Values;

    /// <summary>
    /// Tries to get the type with the specified ID from the type table. If the type with the specified ID exists in the
    /// type table, this method returns true and sets the output parameter to the type; otherwise, this method returns
    /// false and sets the output parameter to null.
    /// </summary>
    /// <param name="id">The type ID of the type to be retrieved from the type table.</param>
    /// <param name="typ">The output parameter that will contain the type with the specified ID if it exists in the type table; otherwise, null.</param>
    /// <returns>true if the type with the specified ID exists in the type table; otherwise, false.</returns>
    public bool GetByID(TypID id, out Type typ)
    {
        if (_byID.TryGetValue(id, out var outType))
        {
            typ = outType;
            return true;
        }
        
        typ = null!;
        return false;
    }

    /// <summary>
    /// Tries to get the type ID of the type with the specified key from the type table. If the type with the specified
    /// key exists in the type table, this method returns true and sets the output parameter to the type ID; otherwise,
    /// this method returns false and sets the output parameter to an invalid type ID.
    /// </summary>
    /// <param name="key">The type key of the type whose type ID is to be retrieved from the type table.</param>
    /// <param name="typ">The output parameter that will contain the type ID of the type with the specified key if it exists in the type table; otherwise, an invalid type ID.</param>
    /// <returns>true if the type with the specified key exists in the type table; otherwise, false.</returns>
    public bool GetByType(TypeKey key, out TypID typ)
    {
        if (_types.TryGetValue(key, out var outID))
        {
            typ = outID;
            return true;
        }
        
        typ = TypID.Invalid;
        return false;
    }
    
    /// <summary>
    /// Checks if the type with the specified ID is of the specified type kind. If the type with the specified ID does not exist in the type table, this method returns false.
    /// </summary>
    /// <param name="typ">The type ID of the type to be checked.</param>
    /// <param name="base">The type kind to be checked against. This is used to distinguish different types in the type system, such as primitive types, table types, function types, etc.</param>
    /// <returns>true if the type with the specified ID exists in the type table and is of the specified type kind; otherwise, false.</returns>
    public bool IsTypeOfKind(TypID typ, TypeKind @base)
    {
        if (!GetByID(typ, out var actualType))
        {
            return false;
        }
        
        return actualType.Kind == @base;
    }
    
    /// <summary>
    /// Creates a new table array type with the specified element type, declares the new type in the type table, and
    /// returns the type ID of the new type.
    /// </summary>
    /// <param name="elementType">The element type of the table array type to be created.</param>
    /// <returns>The type ID of the created table array type.</returns>
    public TypID ArrayOf(Type elementType)
    {
        var arrayType = new TableArrayType(elementType);
        return DeclareType(arrayType);
    }

    /// <summary>
    /// Creates (or returns cached) a <see cref="VariadicType"/> <c>...T</c> over the given element type.
    /// </summary>
    public VariadicType VariadicOf(Type elementType)
    {
        return (VariadicType)DeclareType(new VariadicType(elementType));
    }
    
    /// <summary>
    /// Creates a new table map type with the specified key type and value type, declares the new type in the type table, and
    /// returns the type ID of the new type.
    /// </summary>
    /// <param name="keyType">The key type of the table map type to be created.</param>
    /// <param name="valueType">The value type of the table map type to be created.</param>
    /// <returns>The type ID of the created table map type.</returns>
    public TypID MapOf(Type keyType, Type valueType)
    {
        var mapType = new TableMapType(keyType, valueType);
        return DeclareType(mapType);
    }
    
    /// <summary>
    /// Creates a new tuple type with the specified fields, declares the new type in the type table, and returns the type ID of the new type.
    /// </summary>
    /// <param name="fields">The fields of the tuple type to be created. Each field has a name (which can be null for unnamed fields) and a type.</param>
    /// <returns>The type ID of the created tuple type.</returns>
    public TypID TupleOf(IEnumerable<TupleType.Field> fields)
    {
        var tupleType = new TupleType(fields);
        return DeclareType(tupleType);
    }
    
    /// <summary>
    /// Creates a new tuple type with the specified fields, declares the new type in the type table, and returns the type ID of the new type.
    /// This is an overload of the <see cref="TupleOf(IEnumerable{TupleType.Field})"/> method that allows passing the fields as a params array for convenience.
    /// </summary>
    /// <param name="fields">The fields of the tuple type to be created. Each field has a name (which can be null for unnamed fields) and a type.</param>
    /// <returns>The type ID of the created tuple type.</returns>
    public TypID TupleOf(params TupleType.Field[] fields)
    {
        return TupleOf((IEnumerable<TupleType.Field>)fields);
    }

    /// <summary>
    /// Creates a new function type with the specified parameter types and return type, declares the new type in the
    /// type table, and returns the type ID of the new type.
    /// </summary>
    public TypID FuncOf(IEnumerable<Type> paramTypes, Type returnType, bool isVararg = false, Type? varargType = null, List<int>? defaultParams = null, bool isAsync = false)
    {
        var funcType = new FunctionType(paramTypes, returnType, isVararg, varargType, defaultParams, isAsync);
        return DeclareType(funcType);
    }

    public TypID FuncOf(IEnumerable<Tuple<string, Type>> paramTypes, Type returnType, bool isVararg = false, Type? varargType = null, List<int>? defaultParams = null, bool isAsync = false, TypePredicate? predicate = null, IReadOnlyList<TypeParameterType>? typeParams = null)
    {
        var funcType = new FunctionType(paramTypes, returnType, isVararg, varargType, defaultParams, isAsync)
        {
            Predicate = predicate,
            TypeParams = typeParams ?? [],
        };
        return DeclareType(funcType);
    }

    /// <summary>
    /// Creates a new union type containing the specified member types, declares the new type in the type table,
    /// and returns the type ID of the new type.
    /// </summary>
    public TypID UnionOf(IEnumerable<Type> types)
    {
        var unionType = new UnionType(types);
        return DeclareType(unionType);
    }

    /// <summary>
    /// Creates a new struct type containing the specified fields, declares the new type in the type table,
    /// and returns the type ID of the new type.
    /// </summary>
    public TypID StructOf(IEnumerable<StructType.Field> fields, Type? elementType = null)
    {
        var structType = new StructType(fields, elementType);
        return DeclareType(structType);
    }

    /// <summary>
    /// Creates a new enum type with the specified name, members and base type, declares it in the type table,
    /// and returns the registered type instance.
    /// </summary>
    public EnumType EnumOf(string name, IEnumerable<EnumType.Member> members, Type baseType, string? origin = null)
    {
        var enumType = new EnumType(name, members, baseType) { Origin = origin };
        return (EnumType)DeclareType(enumType);
    }

    /// <summary>The type of the table <paramref name="enumeration"/> compiles to.</summary>
    public EnumTableType TableOf(EnumType enumeration) => enumeration.Table ??= (EnumTableType)DeclareType(new EnumTableType(enumeration));

    /// <summary>The type of the class <paramref name="classType"/> itself.</summary>
    public ClassTableType TableOf(ClassType classType) => classType.Table ??= (ClassTableType)DeclareType(new ClassTableType(classType));

    public ClassType ClassOf(string name, ClassType? baseClass = null, List<InterfaceType>? interfaces = null, bool isAbstract = false, string? origin = null)
    {
        var classType = new ClassType(name, baseClass, interfaces ?? [], isAbstract) { Origin = origin };
        return (ClassType)DeclareType(classType);
    }

    public InterfaceType InterfaceOf(string name, List<InterfaceType>? baseInterfaces = null, bool isIntrinsic = false, string? origin = null)
    {
        var interfaceType = new InterfaceType(name, baseInterfaces ?? []) { IsIntrinsic = isIntrinsic, Origin = origin };
        return (InterfaceType)DeclareType(interfaceType);
    }

    /// <summary>
    /// Creates (or returns cached) a <see cref="TypeParameterType"/> for a generic declaration.
    /// </summary>
    public TypeParameterType TypeParamOf(string name, string ownerKey, int index, TypID? extendsBound = null, List<TypID>? implementsBounds = null)
    {
        var tp = new TypeParameterType(name, ownerKey, index, extendsBound, implementsBounds);
        return (TypeParameterType)DeclareType(tp);
    }

    /// <summary>The literal type of <paramref name="value"/>.</summary>
    public LiteralType LiteralOf(LiteralValue value)
    {
        var baseType = value.Kind switch
        {
            LiteralKind.String => PrimString,
            LiteralKind.Number => PrimNumber,
            _ => PrimBool,
        };
        return (LiteralType)DeclareType(new LiteralType(value, baseType));
    }

    /// <summary>
    /// Creates (or returns cached) a <see cref="ParameterizedType"/> representing a generic
    /// instantiation like <c>List&lt;number&gt;</c>.
    /// </summary>
    public ParameterizedType ParameterizedOf(Type definition, List<TypeArg> args)
    {
        var pt = new ParameterizedType(definition, args);
        return (ParameterizedType)DeclareType(pt);
    }

    /// <summary>
    /// Substitutes type parameter types referenced in <paramref name="t"/> using the supplied
    /// mapping. Types that contain no type parameters are returned unchanged. This is a best-effort
    /// structural substitution used when resolving member accesses on a parameterized receiver.
    /// </summary>
    public Type Substitute(Type t, Dictionary<TypID, Type> subst)
    {
        if (subst.Count == 0) return t;
        if (SubstituteNamed(t, subst) is { } named) return named;
        switch (t)
        {
            case TypeParameterType tp:
                return subst.TryGetValue(tp.ID, out var mapped) ? mapped : t;
            case TableArrayType arr:
            {
                var inner = Substitute(arr.ElementType, subst);
                return ReferenceEquals(inner, arr.ElementType) ? t : DeclareType(new TableArrayType(inner));
            }
            case TableMapType map:
            {
                var k = Substitute(map.KeyType, subst);
                var v = Substitute(map.ValueType, subst);
                return (ReferenceEquals(k, map.KeyType) && ReferenceEquals(v, map.ValueType))
                    ? t : DeclareType(new TableMapType(k, v));
            }
            case UnionType u:
            {
                var changed = false;
                var newTypes = new List<Type>();
                foreach (var mt in u.Types)
                {
                    var nt = Substitute(mt, subst);
                    if (!ReferenceEquals(nt, mt)) changed = true;
                    newTypes.Add(nt);
                }
                return changed ? DeclareType(new UnionType(newTypes)) : t;
            }
            case TupleType tuple:
            {
                var fields = tuple.Fields.Select(field => new TupleType.Field(field.Name, Substitute(field.Type, subst))).ToList();
                return fields.Zip(tuple.Fields).All(pair => ReferenceEquals(pair.First.Type, pair.Second.Type))
                    ? t : DeclareType(new TupleType(fields));
            }
            case VariadicType variadic:
            {
                var element = Substitute(variadic.ElementType, subst);
                return ReferenceEquals(element, variadic.ElementType) ? t : DeclareType(new VariadicType(element));
            }
            case SupertypeOf wildcard:
            {
                var bound = Substitute(wildcard.Bound, subst);
                return ReferenceEquals(bound, wildcard.Bound) ? t : DeclareType(new SupertypeOf(bound));
            }
            case KeyOfType keyOf:
            {
                var target = Substitute(keyOf.Target, subst);
                return ReferenceEquals(target, keyOf.Target) ? t : DeclareType(new KeyOfType(target));
            }
            case UtilityType utility:
            {
                var target = Substitute(utility.Target, subst);
                var keys = utility.Keys == null ? null : Substitute(utility.Keys, subst);
                return ReferenceEquals(target, utility.Target) && ReferenceEquals(keys, utility.Keys)
                    ? t : DeclareType(new UtilityType(utility.Utility, target, keys));
            }
            case IndexedAccessType indexed:
            {
                var target = Substitute(indexed.Target, subst);
                var index = Substitute(indexed.Index, subst);
                return ReferenceEquals(target, indexed.Target) && ReferenceEquals(index, indexed.Index)
                    ? t : DeclareType(new IndexedAccessType(target, index));
            }
            case FunctionType { Overloads.Count: > 0 } overloaded:
            {
                var overloads = overloaded.Overloads.Select(overload => (FunctionType)Substitute(overload, subst)).ToList();
                return overloads.SequenceEqual(overloaded.Overloads) ? t : DeclareType(FunctionType.Overloaded(overloads));
            }
            case FunctionType fn:
            {
                var changed = false;
                var typeParams = SubstituteTypeParams(fn.TypeParams, ref subst);
                if (!ReferenceEquals(typeParams, fn.TypeParams)) changed = true;
                var newParams = new List<Type>();
                foreach (var pt2 in fn.ParamTypes)
                {
                    var np = Substitute(pt2, subst);
                    if (!ReferenceEquals(np, pt2)) changed = true;
                    newParams.Add(np);
                }
                var newVararg = fn.VarargType == null ? null : Substitute(fn.VarargType, subst);
                if (!ReferenceEquals(newVararg, fn.VarargType)) changed = true;
                var newRet = Substitute(fn.ReturnType, subst);
                if (!ReferenceEquals(newRet, fn.ReturnType)) changed = true;
                var newTarget = fn.Predicate == null ? null : Substitute(fn.Predicate.TargetType, subst);
                if (!ReferenceEquals(newTarget, fn.Predicate?.TargetType)) changed = true;
                return changed
                    ? DeclareType(new FunctionType(newParams, fn.ParamNames, newRet, fn.IsVararg, newVararg, fn.DefaultParams, fn.IsAsync)
                    {
                        Predicate = newTarget == null ? null : new TypePredicate(fn.Predicate!.ParamName, newTarget),
                        TypeParams = typeParams,
                    })
                    : t;
            }
            default:
                return t;
        }
    }
}

/// <summary>
/// The type key is a string representation of the type. 
/// </summary>
public sealed class TypeKey(string value) : IEquatable<TypeKey>
{
    /// <summary>
    /// The invalid type key. This is used to represent an invalid type, such as a type that cannot be resolved or a type that is not defined in the type table.
    /// </summary>
    public static readonly TypeKey Invalid = new("<invalid>");
    
    /// <summary>
    /// The string representation of the type.
    /// </summary>
    public string Value { get; } = value;

    #region General object overrides and operators

    public override string ToString()
    {
        return Value;
    }
    
    public static implicit operator string(TypeKey typeKey) => typeKey.Value;
    
    public static implicit operator TypeKey(string value) => new(value);

    public bool Equals(TypeKey? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return Value == other.Value;
    }

    public override bool Equals(object? obj)
    {
        return ReferenceEquals(this, obj) || obj is TypeKey other && Equals(other);
    }

    public override int GetHashCode()
    {
        return Value.GetHashCode();
    }

    public static bool operator ==(TypeKey? left, TypeKey? right)
    {
        return Equals(left, right);
    }

    public static bool operator !=(TypeKey? left, TypeKey? right)
    {
        return !Equals(left, right);
    }

    #endregion
}