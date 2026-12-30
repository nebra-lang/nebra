using System.Collections.Immutable;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// What is known about places inside of loops. A loop is checked with what is known in front of it. When its body assigns
/// a value that does not fit to that, it is checked again with what holds at the start of every round.
/// </summary>
public sealed partial class InferTypesPass
{
    /// <summary>How often a loop is checked before everything it assigns is only known by its declaration.</summary>
    private const int LoopRounds = 4;

    /// <summary>What is known at each <c>break</c> and each <c>continue</c> that leaves or repeats a loop.</summary>
    private sealed class LoopJumps
    {
        public List<ImmutableDictionary<AccessPath, TypID>> Breaks { get; } = [];
        public List<ImmutableDictionary<AccessPath, TypID>> Continues { get; } = [];
    }

    /// <summary>The loops around the statement being checked, the innermost first.</summary>
    private readonly Stack<LoopJumps> _loops = new();

    /// <summary>
    /// What held at the start of the loops inside of one that is checked for the first time. When that is
    /// checked again, they start with it, so that nested loops do not multiply the rounds.
    /// </summary>
    private readonly Dictionary<Stmt, ImmutableDictionary<AccessPath, TypID>> _loopStarts = new(ReferenceEqualityComparer.Instance);

    /// <summary>The number of loops around the statement being checked that may be checked again.</summary>
    private int _repeatedLoops;

    private void NoteBreak(int depth) => _loops.ElementAtOrDefault(depth - 1)?.Breaks.Add(_narrowed);

    private void NoteContinue() => _loops.ElementAtOrDefault(0)?.Continues.Add(_narrowed);

    /// <summary>
    /// Checks a <c>while</c> loop. What follows it runs when the condition was false or a <c>break</c> was reached, and only
    /// after a <c>break</c> when the condition is always true.
    /// </summary>
    private void ResolveWhile(PassContext pc, WhileStmt loop) => ResolveLoop(pc, loop, [loop.Condition, .. loop.Body], () =>
    {
        SynthesizeExpr(pc, loop.Condition);
        var outcome = AnalyzeCondition(pc, loop.Condition);
        _narrowed = outcome.True;
        var jumps = ResolveLoopBody(pc, loop.Body);
        var repeats = EndsOf(pc, loop.Body, jumps);
        _narrowed = outcome.False;
        ContinueFrom(pc, ControlFlow.IsAlwaysTrue(loop.Condition) ? jumps.Breaks : [_narrowed, .. jumps.Breaks]);
        return repeats;
    });

    /// <summary>Checks a <c>repeat</c> loop, whose condition is reached from the end of its body and from each <c>continue</c>.</summary>
    private void ResolveRepeat(PassContext pc, RepeatStmt loop) => ResolveLoop(pc, loop, [.. loop.Body, loop.Condition], () =>
    {
        var jumps = ResolveLoopBody(pc, loop.Body);
        var ends = EndsOf(pc, loop.Body, jumps);
        ContinueFrom(pc, ends);
        SynthesizeExpr(pc, loop.Condition);
        var outcome = AnalyzeCondition(pc, loop.Condition);
        _narrowed = outcome.True;
        ContinueFrom(pc, ControlFlow.IsAlwaysFalse(loop.Condition) ? jumps.Breaks : [_narrowed, .. jumps.Breaks]);
        return ends.Count == 0 ? [] : [outcome.False];
    });

    /// <summary>Resolves the body of a <c>for</c> loop, which may run any number of times.</summary>
    private void ResolveForBody(PassContext pc, Stmt loop, List<Stmt> body) => ResolveLoop(pc, loop, [.. body], () =>
    {
        var start = _narrowed;
        var jumps = ResolveLoopBody(pc, body);
        var ends = EndsOf(pc, body, jumps);
        _narrowed = start;
        ContinueFrom(pc, [start, .. ends, .. jumps.Breaks]);
        return ends;
    });

    private LoopJumps ResolveLoopBody(PassContext pc, List<Stmt> body)
    {
        var jumps = new LoopJumps();
        _loops.Push(jumps);
        _loopDepth++;
        ResolveStmts(pc, body);
        _loopDepth--;
        _loops.Pop();
        return jumps;
    }

    /// <summary>What is known at each <c>goto</c> of the function being checked, by the label it leads to.</summary>
    private readonly List<(string Label, ImmutableDictionary<AccessPath, TypID> Known)> _jumps = [];

    /// <summary>
    /// Notes that <paramref name="label"/>, which is at <paramref name="position"/> in <paramref name="block"/>, is reached from the
    /// statement before it and from each <c>goto</c> above it. Where one below leads back to it, the rest of the block is a loop, which
    /// is checked here; the result tells so.
    /// </summary>
    private bool ResolveLabel(PassContext pc, LabelStmt label, List<Stmt> block, int position, int outside)
    {
        var ends = JumpsTo(outside);
        if (ReachesEnd(pc, block[..position])) ends.Add(_narrowed);
        ContinueFrom(pc, ends);

        List<Node> below = [.. block[(position + 1)..]];
        if (!below.Exists(statement => Codegen.VariableUsage.OwnNodes(statement).Any(node => node is GotoStmt jump && jump.LabelName.Name == label.Name.Name))) return false;

        ResolveLoop(pc, label, below, () =>
        {
            var above = _jumps.Count;
            ResolveFrom(pc, block, position + 1, outside);
            return JumpsTo(above);
        });
        return true;

        List<ImmutableDictionary<AccessPath, TypID>> JumpsTo(int first)
        {
            var known = _jumps.Skip(first).Where(jump => jump.Label == label.Name.Name).Select(jump => jump.Known).ToList();
            for (var last = _jumps.Count - 1; last >= first; last--)
                if (_jumps[last].Label == label.Name.Name) _jumps.RemoveAt(last);
            return known;
        }
    }

    /// <summary>What is known wherever a round of a loop ends: at the end of its body and at each <c>continue</c>.</summary>
    private List<ImmutableDictionary<AccessPath, TypID>> EndsOf(PassContext pc, List<Stmt> body, LoopJumps jumps) =>
        ReachesEnd(pc, body) ? [_narrowed, .. jumps.Continues] : jumps.Continues;

    /// <summary>
    /// Checks <paramref name="loop"/>, of which <paramref name="repeated"/> runs in every round. <paramref name="check"/> does so
    /// once and returns what is known wherever the next round starts.
    /// </summary>
    private void ResolveLoop(PassContext pc, Stmt loop, List<Node> repeated, Func<List<ImmutableDictionary<AccessPath, TypID>>> check)
    {
        var start = WithoutHeld(_narrowed);
        ForgetAssignedIn(repeated);
        var lasting = _narrowed;
        if (lasting.Count == start.Count || repeated.Exists(DeclaresType))
        {
            check();
            return;
        }

        if (_repeatedLoops == 0) _loopStarts.Clear();
        else if (_loopStarts.TryGetValue(loop, out var earlier)) start = StartOf(earlier);

        for (var round = 1; round < LoopRounds && start.Count > lasting.Count; round++)
        {
            _narrowed = start;
            var state = NoteState(pc);
            _repeatedLoops++;
            var next = StartOf([.. check()]);
            _repeatedLoops--;
            if (IsWithin(pc, next, start)) return;

            TakeBack(pc, state);
            _loopStarts[loop] = start = next;
        }

        _narrowed = lasting;
        check();

        ImmutableDictionary<AccessPath, TypID> StartOf(params ImmutableDictionary<AccessPath, TypID>[] ends) =>
            ends.Aggregate(start, (one, other) => Meet(pc, one, other)).SetItems(lasting);
    }

    /// <summary>Whether <paramref name="known"/> tells as much about every place as <paramref name="assumed"/> does.</summary>
    private bool IsWithin(PassContext pc, ImmutableDictionary<AccessPath, TypID> known, ImmutableDictionary<AccessPath, TypID> assumed) =>
        assumed.All(place => known.TryGetValue(place.Key, out var type)
            && (type == place.Value || MembersOf(pc, type).Select(member => member.ID).ToHashSet().IsSubsetOf(MembersOf(pc, place.Value).Select(member => member.ID))));

    private static bool DeclaresType(Node node) =>
        node is ClassDecl or InterfaceDecl or EnumDecl or ExtendDecl || node is ExportStmt export && DeclaresType(export.Declaration) || NodeTree.Children(node).Exists(DeclaresType);
}
