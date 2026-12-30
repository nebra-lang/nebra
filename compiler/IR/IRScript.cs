using Nebra.Diagnostics;

namespace Nebra.IR;

public class IRScript(NodeID id, TextSpan span) : Node(id, span)
{
    public List<Stmt> Body { get; init; } = [];
    public ReturnStmt? Return { get; set; }

    /// <summary>Every import and re-export of the file.</summary>
    public IEnumerable<ImportStmt> Imports => Body.OfType<ImportStmt>();
}
