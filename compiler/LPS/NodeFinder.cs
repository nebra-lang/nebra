using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.LPS;

public static class NodeFinder
{
    /// <summary>The innermost node around the one-based position, or null outside of every statement.</summary>
    public static Node? Find(IRScript script, int line, int col)
    {
        Node? best = null;
        foreach (var statement in script.Body) Search(statement, line, col, ref best);
        if (script.Return != null) Search(script.Return, line, col, ref best);
        return best;
    }

    /// <summary>The name written at the one-based position, or null when there is none.</summary>
    public static NameRef? FindNameRef(IRScript script, int line, int col)
    {
        return FindName(script, line, col)?.Name;
    }

    /// <summary>The name written at the one-based position and what it does there, or null when there is none.</summary>
    public static WrittenName? FindName(IRScript script, int line, int col) => Find(script, line, col, written => !IsKey(written));

    /// <summary>The text at the one-based position that stands for a name, as in <c>point["x"]</c>, or null when there is none.</summary>
    public static WrittenName? FindKey(IRScript script, int line, int col) => Find(script, line, col, IsKey);

    private static WrittenName? Find(IRScript script, int line, int col, Func<WrittenName, bool> isMeant)
    {
        WrittenName? best = null;
        foreach (var written in NameWalker.In(script).Where(isMeant))
        {
            if (Contains(written.Name.Span, line, col)) best = written;
        }

        return best;
    }

    private static bool IsKey(WrittenName written) => written.Role is WrittenRole.IndexKey or WrittenRole.TypeKey;

    /// <summary>Every name in <paramref name="script"/> that is bound to a symbol.</summary>
    public static List<NameRef> CollectAllNameRefs(IRScript script)
    {
        return CollectAllNames(script).Where(nameRef => nameRef.Sym != SymID.Invalid).ToList();
    }

    /// <summary>
    /// Every name in <paramref name="script"/>, including member names - fields, methods,
    /// accessors - which are not bound to symbols but resolved through their receiver's type.
    /// </summary>
    public static List<NameRef> CollectAllNames(IRScript script) => WithoutKeys(NameWalker.In(script));

    /// <summary>
    /// Returns the span of the name <paramref name="decl"/> introduces as <paramref name="name"/>,
    /// which is the first occurrence of that name inside the declaration. Falls back to the span of
    /// the whole declaration when it does not write the name itself.
    /// </summary>
    public static TextSpan DeclaredNameSpan(Node decl, string name)
    {
        return DeclaredName(decl, name)?.Span ?? decl.Span;
    }

    /// <summary>
    /// Returns the name <paramref name="decl"/> introduces as <paramref name="name"/>: the first
    /// occurrence of that name inside the declaration, or null when it does not write it. A statement
    /// may introduce several variables of one name, as each arm of a <c>match</c> does; the one meant
    /// is told by its <paramref name="symbol"/>.
    /// </summary>
    public static NameRef? DeclaredName(Node decl, string name, SymID? symbol = null)
    {
        var written = NameWalker.In(decl).Where(candidate => candidate.Name.Name == name).ToList();
        var introduced = written.Where(candidate => ReferenceEquals(candidate.Owner, decl)
            && candidate.Role is WrittenRole.Declaration or WrittenRole.TypeParameter).ToList();
        var bound = introduced.Where(candidate => candidate.Name.Sym == symbol).ToList();

        return (bound.Count > 0 ? bound : introduced.Count > 0 ? introduced : written)
            .Select(candidate => candidate.Name)
            .OrderBy(nameRef => nameRef.Span.StartLn)
            .ThenBy(nameRef => nameRef.Span.StartCol)
            .FirstOrDefault();
    }

    /// <summary>Every name written inside <paramref name="statement"/>, bound to a symbol or not.</summary>
    public static List<NameRef> CollectNames(Stmt statement) => WithoutKeys(NameWalker.In(statement));

    /// <summary><paramref name="statement"/> and every node nested inside it.</summary>
    public static IEnumerable<Node> Subtree(Stmt statement) => NodeTree.Index(statement).Values;

    /// <summary><paramref name="expression"/> and every node nested inside it.</summary>
    public static IEnumerable<Node> Subtree(Expr expression) => NodeTree.Index(expression).Values;

    public static Dictionary<NodeID, Node> BuildNodeRegistry(IRScript script) => NodeTree.Index(script);

    /// <summary>
    /// The innermost call around the position: a function or method call, a <c>new</c> or a
    /// <c>super(...)</c>, wherever it sits, class members included.
    /// </summary>
    public static Expr? FindEnclosingCall(IRScript script, int line, int col)
    {
        Expr? best = null;
        foreach (var node in NodeTree.Index(script).Values)
        {
            if (node is not (FunctionCallExpr or MethodCallExpr or NewExpr or SuperCallExpr)) continue;
            if (!Contains(node.Span, line, col) || !IsTighter(node, best)) continue;
            best = (Expr)node;
        }

        return best;
    }

    /// <summary>The names of <paramref name="names"/> written as names, without the texts that stand for one.</summary>
    private static List<NameRef> WithoutKeys(List<WrittenName> names)
    {
        return names
            .Where(written => !IsKey(written))
            .Select(written => written.Name)
            .ToList();
    }

    private static void Search(Node node, int line, int col, ref Node? best)
    {
        if (!Contains(node.Span, line, col)) return;
        if (IsTighter(node, best)) best = node;

        foreach (var child in NodeTree.Children(node)) Search(child, line, col, ref best);
    }

    /// <summary>Whether <paramref name="span"/> holds the one-based position or ends at it.</summary>
    public static bool Contains(TextSpan span, int line, int col)
    {
        if (line < span.StartLn || line > span.EndLn) return false;
        if (line == span.StartLn && col < span.StartCol) return false;
        if (line == span.EndLn && col > span.EndCol) return false;
        return true;
    }

    private static bool IsTighter(Node candidate, Node? current)
    {
        if (current == null) return true;
        var cs = candidate.Span;
        var bs = current.Span;
        var cLines = cs.EndLn - cs.StartLn;
        var bLines = bs.EndLn - bs.StartLn;
        if (cLines < bLines) return true;
        if (cLines == bLines)
            return (cs.EndCol - cs.StartCol) < (bs.EndCol - bs.StartCol);
        return false;
    }
}
