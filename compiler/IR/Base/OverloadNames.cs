namespace Nebra.IR;

/// <summary>
/// Names the Lua functions holding the overloads of classes. A name says the parameter types, as in
/// <c>put__number</c>, and gets a number behind it where a member of the program or another
/// overload has it already. Everything compiled against the class goes by these names, so the
/// declarations of a library write down those that differ from what the parameter types give.
/// </summary>
public static class OverloadNames
{
    /// <summary>The name constructors are found under in the table of their class.</summary>
    public const string Constructor = "new";

    /// <summary>What the names of constructors start with, in the ways a class may be created.</summary>
    private static readonly string[] ConstructorPrefixes = [Constructor, "__nebra_init", "Constructor"];

    /// <summary>
    /// Names the overloads of <paramref name="classType"/>, whose base classes have theirs, around
    /// the names in <paramref name="taken"/> that the classes extending it use. For a class compiled
    /// elsewhere, <paramref name="written"/> gives the names its declaration writes down.
    /// </summary>
    public static void Assign(ClassType classType, IEnumerable<string> taken, WrittenOverloadNames written)
    {
        classType.MethodOverloadNames.Clear();
        classType.StaticMethodOverloadNames.Clear();
        classType.ConstructorNames.Clear();
        if (!classType.IsCompiledFromSource) return;

        var used = Type.ClassChainOf(classType).SelectMany(NamesIn).Concat(taken).Concat(written.All).ToHashSet(StringComparer.Ordinal);
        foreach (var isStatic in new[] { false, true })
        {
            foreach (var (name, functions) in Declared(classType, isStatic))
            {
                if (OverloadSignature.VisibleOverloads(classType, name, isStatic).Count > 1)
                    NamesOf(classType, isStatic)[name] = Choose(classType, name, functions, isStatic, (isStatic ? written.StaticMethods : written.Methods).GetValueOrDefault(name) ?? [], used);
            }
        }

        if (classType.ConstructorOverloads.Count < 2) return;

        var members = Type.ClassChainOf(classType).SelectMany(MembersOf).Concat(written.All).ToHashSet(StringComparer.Ordinal);
        foreach (var (index, constructor) in classType.ConstructorOverloads.Index())
        {
            classType.ConstructorNames.Add(written.Constructors.ElementAtOrDefault(index)
                ?? Unused(OverloadSignature.VariantName(Constructor, constructor, false), IsTaken, members));
        }

        bool IsTaken(string name) => ConstructorPrefixes.Any(prefix => members.Contains(prefix + name[Constructor.Length..]));
    }

    /// <summary>
    /// The name of the Lua function holding the overload of <paramref name="name"/> that
    /// <paramref name="classType"/> declares at <paramref name="index"/>, or <c>null</c> when it is
    /// the only one and has the plain name. An instantiation such as <c>Box&lt;number&gt;</c> has
    /// the names of its generic definition, which is the class that is emitted.
    /// </summary>
    public static string? Of(ClassType classType, string name, int index, bool isStatic) =>
        NamesOf(classType.Definition, isStatic).GetValueOrDefault(name)?.ElementAtOrDefault(index);

    /// <summary>
    /// Whether <paramref name="classType"/> emits the overloads of <paramref name="name"/> it
    /// declares as functions of their own, with a dispatcher under the plain name.
    /// </summary>
    public static bool IsSplit(ClassType classType, string name, bool isStatic) => NamesOf(classType.Definition, isStatic).ContainsKey(name);

    /// <summary>
    /// The names of the Lua functions <paramref name="classType"/> holds the overloads of its methods
    /// in, which classes extending it inherit. Nobody calls a constructor through another class.
    /// </summary>
    public static IEnumerable<string> GeneratedIn(ClassType classType) =>
        classType.Definition.MethodOverloadNames.Values.Concat(classType.Definition.StaticMethodOverloadNames.Values).SelectMany(names => names);

    /// <summary>The names of the members <paramref name="classType"/> declares itself.</summary>
    public static IEnumerable<string> MembersOf(ClassType classType) =>
        classType.InstanceFields.Keys.Concat(classType.Methods.Keys).Concat(classType.StaticMethods.Keys)
            .Concat(classType.Getters.Keys).Concat(classType.Setters.Keys);

    internal static Dictionary<string, List<FunctionType>> Declared(ClassType classType, bool isStatic) =>
        isStatic ? classType.StaticMethodOverloads : classType.MethodOverloads;

    private static Dictionary<string, List<string>> NamesOf(ClassType classType, bool isStatic) =>
        isStatic ? classType.StaticMethodOverloadNames : classType.MethodOverloadNames;

    private static IEnumerable<string> NamesIn(ClassType classType) => MembersOf(classType).Concat(GeneratedIn(classType));

    /// <summary>
    /// An overload replacing an inherited one takes its name, so calls made for the base class reach
    /// it. That is not what its own types give where the base class is generic: the function for
    /// <c>put(value: T)</c> of a <c>Box&lt;T&gt;</c> is replaced by <c>put(value: number)</c>.
    /// </summary>
    private static List<string> Choose(ClassType classType, string name, List<FunctionType> functions, bool isStatic, List<string?> written, HashSet<string> used)
    {
        var inherited = classType.BaseClass == null ? [] : OverloadSignature.VisibleOverloads(classType.BaseClass, name, isStatic);
        var names = new List<string>();
        foreach (var (index, function) in functions.Index())
        {
            var key = OverloadSignature.Key(function, !isStatic);
            var replaced = inherited.Where(overload => OverloadSignature.Key(overload.Function, !isStatic) == key).Select(overload => overload.LuaName).OfType<string>();
            names.Add(written.ElementAtOrDefault(index) ?? replaced.FirstOrDefault(candidate => !names.Contains(candidate))
                ?? Unused(OverloadSignature.VariantName(name, function, !isStatic), used.Contains, used));
        }

        return names;
    }

    private static string Unused(string name, Func<string, bool> isTaken, HashSet<string> used)
    {
        var unused = name;
        for (var number = 2; isTaken(unused); number++) unused = $"{name}_{number}";
        used.Add(unused);
        return unused;
    }
}

/// <summary>
/// The names a declaration writes above the overloads of a class compiled elsewhere, at the index of
/// each overload and <c>null</c> where it writes none.
/// </summary>
public sealed record WrittenOverloadNames(Dictionary<string, List<string?>> Methods, Dictionary<string, List<string?>> StaticMethods, List<string?> Constructors)
{
    /// <summary>What a class of this build has.</summary>
    public static WrittenOverloadNames None { get; } = new([], [], []);

    internal IEnumerable<string> All => Methods.Values.Concat(StaticMethods.Values).SelectMany(names => names).Concat(Constructors).OfType<string>();
}
