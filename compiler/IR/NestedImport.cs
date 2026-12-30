using Nebra.Diagnostics;

namespace Nebra.IR;

/// <summary>An import written inside of a block instead of at the top level of its file.</summary>
/// <param name="Import">The import.</param>
/// <param name="Block">The statements it is one of.</param>
/// <param name="Reach">The part of the source in which what it brings in is known.</param>
/// <param name="IsDeferred">Whether it stands in a function, so its module is loaded when the function runs and not together with the file.</param>
public sealed record NestedImport(ImportStmt Import, List<Stmt> Block, TextSpan Reach, bool IsDeferred)
{
    /// <summary>Whether <paramref name="use"/> starts where the import is known.</summary>
    public bool Reaches(TextSpan use) =>
        (use.StartLn, use.StartCol).CompareTo((Reach.StartLn, Reach.StartCol)) >= 0 && (use.StartLn, use.StartCol).CompareTo((Reach.EndLn, Reach.EndCol)) <= 0;
}
