using Nebra.IR;

namespace Nebra.LPS;

/// <summary>
/// What the cursor points at: a name bound to a symbol, or a member - a field, method or
/// accessor - identified by the name it was declared under.
/// </summary>
public sealed record CursorTarget(WrittenName Written, SymID Symbol, NameRef? MemberDeclaration)
{
    public NameRef Name => Written.Name;

    public bool IsMember => MemberDeclaration != null;

    /// <summary>Finds the target at a one-based <paramref name="line"/> and <paramref name="col"/>.</summary>
    public static CursorTarget? At(AnalysisResult result, int line, int col)
    {
        if (result.Snapshot.Names.NameAt(result, line, col) is not { } written)
        {
            return null;
        }

        if (written.Name.Sym != SymID.Invalid)
        {
            return new CursorTarget(written, written.Name.Sym, null);
        }

        var names = result.Snapshot.Names;
        var isMember = written.Role == WrittenRole.MemberDeclaration || names.TargetsOf(result, written).Any(target => target is MemberTarget or ExtensionTarget);
        var declaration = written.Role == WrittenRole.MemberDeclaration ? written.Name : names.DeclarationsOf(result, written).FirstOrDefault();
        return isMember && declaration != null ? new CursorTarget(written, SymID.Invalid, declaration) : null;
    }
}
