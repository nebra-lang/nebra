using Nebra.Diagnostics;

namespace Nebra.IR;

public class IRScript(NodeID id, TextSpan span) : Node(id, span)
{
    public List<Stmt> Body { get; init; } = [];
    public ReturnStmt? Return { get; set; }

    /// <summary>The documentation of the file itself, from the comment at its top.</summary>
    public Nebra.Doc.DocComment? Doc { get; set; }
}
