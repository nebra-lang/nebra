using Nebra.Diagnostics;

namespace Nebra.IR;

public class IRScript(NodeID id, TextSpan span) : Node(id, span)
{
    public List<Stmt> Body { get; init; } = [];
    public ReturnStmt? Return { get; set; }

    /// <summary>The imports written inside of functions and other blocks.</summary>
    public List<NestedImport> NestedImports { get; init; } = [];

    /// <summary>Every import and re-export of the file, with those of the modules it declares and those inside of blocks.</summary>
    public IEnumerable<ImportStmt> Imports => TopLevelImports.Concat(NestedImports.Select(nested => nested.Import));

    /// <summary>The imports that run when the file is loaded, which leaves out those inside of functions.</summary>
    public IEnumerable<ImportStmt> ImportsWhenLoaded => TopLevelImports.Concat(NestedImports.Where(nested => !nested.IsDeferred).Select(nested => nested.Import));

    private IEnumerable<ImportStmt> TopLevelImports => Body.SelectMany(statement => statement switch
    {
        ImportStmt import => [import],
        DeclareModuleDecl module => module.Imports,
        _ => Enumerable.Empty<ImportStmt>(),
    });

    /// <summary>The documentation of the file itself, from the comment at its top.</summary>
    public Nebra.Doc.DocComment? Doc { get; set; }
}
