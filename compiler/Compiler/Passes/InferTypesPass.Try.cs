using System.Collections.Immutable;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// The number of try, catch and finally blocks around the statement being checked, within the
    /// function it belongs to. Their code runs in a function of its own under <c>pcall</c>, so no
    /// <c>break</c>, <c>continue</c> or <c>goto</c> can leave them.
    /// </summary>
    private int _tryDepth;

    /// <summary>The number of finally blocks around the statement being checked, which cannot return.</summary>
    private int _finallyDepth;

    /// <summary>
    /// The number of <c>&lt;close&gt;</c> variables in scope, within the function the statement
    /// belongs to, on a target that does not close them itself. What follows one in its block runs
    /// in a function of its own there.
    /// </summary>
    private int _closeDepth;

    /// <summary>
    /// The labels in the innermost block around the statement that runs in a function of its own,
    /// which are all a <c>goto</c> can reach, or <c>null</c> when there is no such block.
    /// </summary>
    private HashSet<string>? _enclosedLabels;

    private static HashSet<string> LabelsIn(IEnumerable<Stmt> block) =>
        block.SelectMany(Codegen.VariableUsage.OwnNodes).OfType<LabelStmt>().Select(label => label.Name.Name).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Checks a try statement. A loop around it is out of reach of its blocks, and the error a
    /// catch clause binds may be any value <c>error</c> was given. The body may stop anywhere, so
    /// what the clauses know about a place it assigns is over.
    /// </summary>
    private void ResolveTry(PassContext pc, TryStmt tryStmt)
    {
        var (enclosingLoops, enclosingLabels) = (_loopDepth, _enclosedLabels);
        _loopDepth = 0;
        _tryDepth++;
        try
        {
            var entry = _narrowed;
            var ends = new List<ImmutableDictionary<AccessPath, TypID>>();
            ResolveEnclosed(tryStmt.Body, ends);

            if (tryStmt.Catch != null)
            {
                _narrowed = entry;
                ForgetAssignedIn(tryStmt.Body);
                if (tryStmt.Catch.Name is { } name && name.Sym != SymID.Invalid)
                    pc.Pkg!.Syms.SetType(name.Sym, pc.Types.PrimAny.ID);
                ResolveEnclosed(tryStmt.Catch.Body, ends);
            }

            if (tryStmt.Finally != null)
            {
                _narrowed = entry;
                ForgetAssignedIn([.. tryStmt.Body, .. tryStmt.Catch?.Body ?? []]);
                _finallyDepth++;
                ResolveEnclosed(tryStmt.Finally, []);
                _finallyDepth--;
            }

            ContinueFrom(pc, ends);
            if (tryStmt.Finally != null) ForgetAssignedIn(tryStmt.Finally);
        }
        finally
        {
            _tryDepth--;
            (_loopDepth, _enclosedLabels) = (enclosingLoops, enclosingLabels);
        }

        void ResolveEnclosed(List<Stmt> block, List<ImmutableDictionary<AccessPath, TypID>> ends)
        {
            _enclosedLabels = LabelsIn(block);
            ResolveBranch(pc, block, ends);
        }
    }
}
