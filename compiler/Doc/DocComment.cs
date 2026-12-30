namespace Nebra.Doc;

/// <summary>
/// A parsed LuaCATS-style documentation comment attached to a declaration.
/// The free-form summary lives in <see cref="Summary"/>; tagged fragments
/// (<c>@param</c>, <c>@return</c>, ...) are split out so consumers can render
/// or query them independently.
/// </summary>
public sealed class DocComment
{
    /// <summary>
    /// The lines of the comment as they were written, without the comment markers, so a
    /// declaration file can repeat them unchanged.
    /// </summary>
    public IReadOnlyList<string> Lines { get; init; } = [];

    /// <summary>
    /// The first paragraph of the free-form text, as Markdown with its line breaks. Later
    /// paragraphs go into <see cref="Remarks"/>.
    /// </summary>
    public string Summary { get; init; } = string.Empty;

    /// <summary>Everything after <see cref="Summary"/> that belongs to no tag, as Markdown.</summary>
    public string Remarks { get; init; } = string.Empty;

    /// <summary><see cref="Summary"/> in one line and without the marker of a heading, for lists of modules.</summary>
    public string Headline => string.Join(' ', Summary.TrimStart('#').Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    public List<DocParam> Params { get; init; } = [];
    public List<DocReturn> Returns { get; init; } = [];

    /// <summary>The conditions under which an error is raised, one per <c>@throws</c>.</summary>
    public List<string> Throws { get; init; } = [];

    /// <summary>The fields described with <c>@field</c> in the comment of the type they belong to.</summary>
    public List<DocParam> Fields { get; init; } = [];
    public List<string> See { get; init; } = [];
    public List<string> Examples { get; init; } = [];
    public List<DocOverload> Overloads { get; init; } = [];
    public List<DocGeneric> Generics { get; init; } = [];

    public bool Deprecated { get; init; }

    /// <summary>Optional reason supplied with <c>@deprecated &lt;reason&gt;</c>.</summary>
    public string? DeprecatedReason { get; init; }

    public bool Async { get; init; }
    public bool NoDiscard { get; init; }
    public string? Since { get; init; }
    public DocVisibility Visibility { get; init; } = DocVisibility.Default;

    /// <summary>Unknown/extension <c>@</c>-tags, keyed by tag name.</summary>
    public Dictionary<string, List<string>> Custom { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// This comment with the declared types of the parameters and the return value filled in where
    /// it names none itself.
    /// </summary>
    public DocComment WithDeclaredTypes(Func<string, string?> parameterType, string? returnType) => new()
    {
        Lines = Lines,
        Summary = Summary,
        Remarks = Remarks,
        Params = Params.Select(parameter => new DocParam(parameter.Name, parameter.Optional, parameter.TypeText ?? parameterType(parameter.Name), parameter.Description)).ToList(),
        Returns = Returns is [{ TypeText: null } returned] ? [new DocReturn(returned.Name, returnType, returned.Description)] : Returns,
        Throws = Throws,
        Fields = Fields,
        See = See,
        Examples = Examples,
        Overloads = Overloads,
        Generics = Generics,
        Deprecated = Deprecated,
        DeprecatedReason = DeprecatedReason,
        Async = Async,
        NoDiscard = NoDiscard,
        Since = Since,
        Visibility = Visibility,
        Custom = Custom,
    };

    public bool IsEmpty =>
        string.IsNullOrEmpty(Summary)
        && string.IsNullOrEmpty(Remarks)
        && Params.Count == 0
        && Returns.Count == 0
        && Throws.Count == 0
        && Fields.Count == 0
        && See.Count == 0
        && Examples.Count == 0
        && Overloads.Count == 0
        && Generics.Count == 0
        && !Deprecated && !Async && !NoDiscard
        && Since == null
        && Visibility == DocVisibility.Default
        && Custom.Count == 0;
}

public enum DocVisibility { Default, Public, Private, Protected, Package }

public sealed class DocParam(string name, bool optional, string? typeText, string description)
{
    public string Name { get; } = name;
    public bool Optional { get; } = optional;
    public string? TypeText { get; } = typeText;
    public string Description { get; } = description;
}

public sealed class DocReturn(string? name, string? typeText, string description)
{
    public string? Name { get; } = name;
    public string? TypeText { get; } = typeText;
    public string Description { get; } = description;
}

public sealed class DocGeneric(string name, string? bound, string description = "")
{
    public string Name { get; } = name;
    public string? Bound { get; } = bound;
    public string Description { get; } = description;
}

public sealed class DocOverload(string raw)
{
    public string Raw { get; } = raw;
}
