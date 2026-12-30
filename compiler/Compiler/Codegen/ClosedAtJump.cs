using Nebra.IR;

namespace Nebra.Compiler.Codegen;

/// <summary>
/// Finds the blocks Lua 5.4 does not close every variable for. A jump to a label at the end of a block closes what
/// is declared behind the locals in scope at the label. Locals declared behind the block the jump leaves count as
/// well, although they take the place a <c>&lt;close&gt;</c> variable of that block had, which then stays open.
/// </summary>
internal static class ClosedAtJump
{
    /// <summary>Whether a <c>continue</c> in <paramref name="body"/> to a label at its end would leave a variable open.</summary>
    public static bool IsMissedByContinue(IReadOnlyList<Stmt> body) => IsMissed(body, statement => statement is ContinueStmt, entersLoops: false);

    /// <summary>
    /// The number of statements in front of the labels a block ends with, if a <c>goto</c> to one of them would leave
    /// a variable open.
    /// </summary>
    public static int? MissedBeforeEndLabels(IReadOnlyList<Stmt> body)
    {
        var labels = body.Reverse().TakeWhile(statement => statement is LabelStmt).Cast<LabelStmt>().Select(label => label.Name.Name).ToHashSet();
        if (labels.Count == 0) return null;

        var end = body.Count - labels.Count;
        return IsMissed(body.Take(end).ToList(), statement => statement is GotoStmt jump && labels.Contains(jump.LabelName.Name), entersLoops: true) ? end : null;
    }

    /// <summary>The <c>&lt;close&gt;</c> variable <paramref name="statement"/> declares, if any.</summary>
    public static AttribVar? ClosedVariable(Stmt statement) =>
        (statement is ExportStmt export ? export.Declaration : statement) is LocalDecl local ? local.Variables.FirstOrDefault(variable => variable.IsClosed) : null;

    private static bool IsMissed(IReadOnlyList<Stmt> body, Func<Stmt, bool> isJump, bool entersLoops)
    {
        var lastLocal = body.Count - 1;
        while (lastLocal >= 0 && !DeclaresLocal(body[lastLocal])) lastLocal--;
        return body.Take(Math.Max(lastLocal, 0)).Any(statement => BlocksOf(statement, entersLoops).Any(block => LeavesOpen(block, isJump, entersLoops, false)));
    }

    private static bool LeavesOpen(List<Stmt> block, Func<Stmt, bool> isJump, bool entersLoops, bool isOpen)
    {
        foreach (var statement in block)
        {
            if (isOpen && isJump(statement)) return true;
            if (BlocksOf(statement, entersLoops).Any(nested => LeavesOpen(nested, isJump, entersLoops, isOpen))) return true;
            isOpen |= ClosedVariable(statement) != null;
        }

        return false;
    }

    private static bool DeclaresLocal(Stmt statement) => statement is LocalDecl or LocalFunctionDecl or FunctionDecl or EnumDecl or ClassDecl or ImportStmt;

    private static IEnumerable<List<Stmt>> BlocksOf(Stmt statement, bool entersLoops) => statement switch
    {
        DoBlockStmt block => [block.Body],
        IfStmt branch => [branch.Body, .. branch.ElseIfs.Select(clause => clause.Body), branch.ElseBody ?? []],
        MatchStmt match => match.Arms.Select(arm => arm.Body),
        WhileStmt loop when entersLoops => [loop.Body],
        RepeatStmt loop when entersLoops => [loop.Body],
        NumericForStmt loop when entersLoops => [loop.Body],
        GenericForStmt loop when entersLoops => [loop.Body],
        _ => [],
    };
}
