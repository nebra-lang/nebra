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

    /// <summary>What is known after each assignment in the try statements around the statement being checked, which may stop there.</summary>
    private readonly List<ImmutableDictionary<AccessPath, TypID>> _stops = [];

    /// <summary>The number of try statements within the function being checked for which <see cref="_stops"/> is kept.</summary>
    private int _handlers;

    /// <summary>
    /// Checks a try statement. A loop around it is out of reach of its blocks, and the error a
    /// catch clause binds may be any value <c>error</c> was given. The body may stop anywhere, so
    /// a place it assigns may have any of the values it had until then in the clauses.
    /// </summary>
    private void ResolveTry(PassContext pc, TryStmt tryStmt)
    {
        var (enclosingLoops, enclosingLabels) = (_loopDepth, _enclosedLabels);
        var (entry, stops) = (_narrowed, _stops.Count);
        _loopDepth = 0;
        _tryDepth++;
        _handlers++;
        try
        {
            var ends = new List<ImmutableDictionary<AccessPath, TypID>>();
            ResolveEnclosed(tryStmt.Body, ends);

            if (tryStmt.Catch != null)
            {
                StoppedIn(tryStmt.Body);
                if (tryStmt.Catch.Name is { } name && name.Sym != SymID.Invalid)
                    pc.Pkg!.Syms.SetType(name.Sym, pc.Types.PrimAny.ID);
                ResolveEnclosed(tryStmt.Catch.Body, ends);
            }

            if (tryStmt.Finally != null)
            {
                StoppedIn([.. tryStmt.Body, .. tryStmt.Catch?.Body ?? []]);
                _finallyDepth++;
                ResolveEnclosed(tryStmt.Finally, []);
                _finallyDepth--;
            }

            var last = _narrowed;
            ContinueFrom(pc, ends);
            if (tryStmt.Finally != null) RunAlways(tryStmt.Finally, last);
        }
        finally
        {
            _tryDepth--;
            if (--_handlers == 0) _stops.RemoveRange(stops, _stops.Count - stops);
            (_loopDepth, _enclosedLabels) = (enclosingLoops, enclosingLabels);
        }

        void StoppedIn(List<Stmt> blocks)
        {
            _narrowed = entry;
            ForgetAssignedIn(blocks);
            _narrowed = _stops.Skip(stops).Aggregate(WithoutHeld(entry), (one, other) => Meet(pc, one, other)).SetItems(_narrowed);
        }

        void RunAlways(List<Stmt> block, ImmutableDictionary<AccessPath, TypID> known)
        {
            ForgetAssignedIn(block);
            var assigned = block.SelectMany(AssignedIn).ToList();
            _narrowed = _narrowed.SetItems(known.Where(place => place.Key is not HeldPath && assigned.Exists(path => DependsOn(place.Key, path))));
        }

        void ResolveEnclosed(List<Stmt> block, List<ImmutableDictionary<AccessPath, TypID>> ends)
        {
            _enclosedLabels = LabelsIn(block);
            ResolveBranch(pc, block, ends);
        }
    }
}
