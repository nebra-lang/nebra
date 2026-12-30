using Nebra.Diagnostics;

namespace Nebra.IR;

public class IRScript(NodeID id, TextSpan span) : Node(id, span)
{
    public List<Stmt> Body { get; init; } = [];
    public ReturnStmt? Return { get; set; }

    /// <summary>Every import and re-export of the file, with those of the modules it declares.</summary>
    public IEnumerable<ImportStmt> Imports => Body.SelectMany(statement => statement switch
    {
        ImportStmt import => [import],
        DeclareModuleDecl module => module.Imports,
        _ => Enumerable.Empty<ImportStmt>(),
    });

    /// <summary>The documentation of the file itself, from the comment at its top.</summary>
    public Nebra.Doc.DocComment? Doc { get; set; }
}
