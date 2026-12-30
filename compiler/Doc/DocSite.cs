using Nebra.Compiler;

namespace Nebra.Doc;

/// <summary>
/// Static, format-agnostic model of a documentation site: every module known
/// to the project, its file-level doc, and the public symbols it exposes.
/// Built once by <see cref="DocSiteBuilder"/> and consumed by the markdown
/// and HTML renderers.
/// </summary>
public sealed class DocSite
{
    public string ProjectName { get; init; } = "nebra project";
    public string? ProjectVersion { get; init; }
    public List<DocModule> Modules { get; init; } = [];
}

public sealed class DocModule
{
    /// <summary>The slash-separated name the module is imported by, e.g. <c>utils/string</c>.</summary>
    public required string Name { get; init; }

    /// <summary>
    /// The path of its page below <c>modules/</c>, without an extension: <see cref="Name"/> without what
    /// would lead out of the directory or cannot be in the name of a file, as in <c>nebra:test</c>.
    /// </summary>
    public string Page => string.Join('/', Name.Split('/').Select(SourcePaths.FileNameOf));

    /// <summary><see cref="Page"/> as part of an address.</summary>
    public string Address => string.Join('/', Page.Split('/').Select(Uri.EscapeDataString));

    public required string FilePath { get; init; }
    public DocComment? Doc { get; init; }
    public List<DocSymbol> Symbols { get; init; } = [];
}

public enum DocSymbolKind { Function, Class, Interface, Enum, Variable, Extension }
public enum DocMemberKind { Field, Method, Constructor, Accessor, EnumMember, Operator }

public sealed class DocSymbol
{
    public required string Name { get; init; }
    public required DocSymbolKind Kind { get; init; }
    public required string Signature { get; init; }
    public DocComment? Doc { get; init; }
    public List<DocMember> Members { get; init; } = [];
    public List<string> BaseTypes { get; init; } = [];
    public List<string> Implements { get; init; } = [];
}

public sealed class DocMember
{
    public required string Name { get; init; }
    public required DocMemberKind Kind { get; init; }
    public required string Signature { get; init; }
    public DocComment? Doc { get; init; }
}

/// <summary>The headings symbols and members are grouped under.</summary>
internal static class DocHeadings
{
    public static string Of(DocSymbolKind kind) => kind switch
    {
        DocSymbolKind.Class => "Classes",
        _ => kind + "s",
    };

    public static string Of(DocMemberKind kind) => kind switch
    {
        DocMemberKind.Constructor => "Constructor",
        DocMemberKind.EnumMember => "Members",
        _ => kind + "s",
    };
}
