using Nebra.Diagnostics;

namespace Nebra.IR;

/// <summary>
/// The name reference. This is used to refer to a name in the IR, such as a variable, a function, a type, etc. It can
/// be used to refer to a name that is defined in the same module or in another module. It can also be used to refer to
/// a name that is defined in the same scope or in an outer scope. The name reference can be resolved to the actual name
/// definition during name resolution.
/// </summary>
public sealed class NameRef(string name, TextSpan span, SymID? sym = null)
{
    /// <summary>
    /// The name of the name reference. This is the actual name that is being referred to, such as "x", "foo", "Bar", etc.
    /// </summary>
    public string Name { get; } = name;

    /// <summary>
    /// Whether the code is incomplete and has no name in this place, such as behind the dot of
    /// <c>player.</c>. The parser reports that, so nothing else has to be said about the name.
    /// </summary>
    public bool IsMissing => Name.Length == 0;

    /// <summary>
    /// The text span of the name reference. This indicates where in the source code the name reference corresponds to, and can be used for error reporting and other diagnostics.
    /// </summary>
    public TextSpan Span { get; } = span;

    /// <summary>
    /// The symbol ID of the name reference. This is assigned during name resolution, and can be used to reference the actual name definition from other nodes or from external code.
    /// If the name reference cannot be resolved, this will be set to SymID.Invalid.
    /// </summary>
    public SymID Sym { get; set; } = sym ?? SymID.Invalid;

    /// <summary>
    /// All overload candidates for this name reference. Populated when the name refers to
    /// an overloaded function (multiple symbols with the same name in the same scope).
    /// </summary>
    public List<SymID>? Overloads { get; set; }

    /// <summary>
    /// An implicit conversion operator that allows a NameRef to be implicitly converted to its SymID.
    /// </summary>
    public static implicit operator SymID(NameRef nameRef) => nameRef.Sym;
}

/// <summary>The names variables carry in the generated code where they differ from those in the source.</summary>
public sealed class NameMap
{
    private readonly Dictionary<SymID, string> _mangled = [];

    public void Add(SymID symbol, string mangledName) => _mangled[symbol] = mangledName;

    /// <summary>The name <paramref name="symbol"/> was given, or <c>null</c> when it keeps its own.</summary>
    public string? MangledName(SymID symbol) => _mangled.GetValueOrDefault(symbol);
}
