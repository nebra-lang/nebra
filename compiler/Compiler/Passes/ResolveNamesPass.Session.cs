using Nebra.IR;

namespace Nebra.Compiler.Passes;

public sealed partial class ResolveNamesPass
{
    /// <summary>
    /// The names that are globals of the REPL session wherever nothing else declares them, since an
    /// input gave them a value: an earlier one, or the one resolved here.
    /// </summary>
    private readonly HashSet<string> _sessionGlobals = new(StringComparer.Ordinal);

    private readonly Dictionary<string, SymID> _sessionSymbols = new(StringComparer.Ordinal);

    private void FindSessionGlobals(PreparsedFile file)
    {
        _sessionGlobals.Clear();
        _sessionSymbols.Clear();
        if (_context.Config.SessionGlobals.TryGetValue(file.Filename ?? "", out var given)) _sessionGlobals.UnionWith(given);
        foreach (var node in NodeTree.Index(file.Hir).Values)
        {
            var targets = node switch
            {
                AssignStmt assignment => assignment.Targets,
                IncDecExpr step => [step.Target],
                _ => [],
            };
            _sessionGlobals.UnionWith(targets.OfType<NameExpr>().Where(target => Lookup(target.Name, target.ID).Count == 0).Select(target => target.Name.Name));
        }
    }

    /// <summary>
    /// The symbol of the global <paramref name="name"/> of the REPL session, typed as <c>any</c>. An
    /// input is compiled on its own, so it does not see where an earlier one declared the global.
    /// </summary>
    private SymID SessionGlobal(string name)
    {
        if (_sessionSymbols.TryGetValue(name, out var known)) return known;

        return _sessionSymbols[name] = _package.Syms.NewSymbol(SymbolKind.Variable, name, _package.Root, _package.Types.PrimAny.ID, NodeID.Invalid);
    }
}
