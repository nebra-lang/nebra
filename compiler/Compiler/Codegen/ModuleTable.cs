using Nebra.IR;

namespace Nebra.Compiler.Codegen;

/// <summary>How much of the top level of a file is kept in a table, the next one being for a file that does not fit otherwise.</summary>
internal enum TableUse
{
    /// <summary>The names a file has too many of, going by what it declares.</summary>
    WhereNeeded,

    /// <summary>Everything but plain variables, with the functions the compiler adds, such as those of overloads and extension members.</summary>
    Declarations,

    /// <summary>Plain variables as well.</summary>
    Everything,
}

/// <summary>
/// Chooses the top-level names a file keeps in a table instead of in local variables. Lua allows
/// 200 local variables in a function, the code of a file being one, and a function may only use so
/// many variables of the code around it. Only files beyond these limits have such a table.
/// </summary>
internal sealed class ModuleTable
{
    /// <summary>The top-level variables a file may have, which leaves room for helpers and temporary variables.</summary>
    private const int MostLocals = 150;

    /// <summary>The variables of the file a function may use, which leaves room for helpers.</summary>
    private const int UpvalueReserve = 10;

    private readonly HashSet<SymID> _names = [];

    public ModuleTable(IRScript script, PackageContext package, LuaFeatureSet features, TableUse use)
    {
        HoldsGenerated = use != TableUse.WhereNeeded;
        var declared = script.Body.SelectMany(statement => DeclaredBy(statement).Where(entry => IsKept(entry.Name))).ToList();
        var overloaded = declared.GroupBy(entry => entry.Name.Name).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
        var movable = declared.Where(entry => !overloaded.Contains(entry.Name.Name)).ToList();
        if (HoldsGenerated) _names.UnionWith(declared.Where(entry => use == TableUse.Everything || !entry.IsVariable).Select(entry => entry.Name.Sym));
        if (use == TableUse.Everything) return;

        if (declared.Count > MostLocals)
        {
            _names.UnionWith(movable.Where(entry => !entry.IsVariable).Select(entry => entry.Name.Sym));
            if (declared.Count - _names.Count > MostLocals) _names.UnionWith(movable.Select(entry => entry.Name.Sym));
            return;
        }

        var mostUpvalues = features.MostUpvalues - UpvalueReserve;
        if (movable.Count <= mostUpvalues) return;

        var candidates = movable.Select(entry => entry.Name.Sym).ToHashSet();
        foreach (var function in script.Body.SelectMany(OutermostFunctions))
        {
            var used = function.SelectMany(NamesUsedBeneath).Where(candidates.Contains).ToHashSet();
            if (used.Count > mostUpvalues) _names.UnionWith(used);
        }

        bool IsKept(NameRef name) => !LuaEnvironment.IsVariable(name.Name, features) && package.Syms.GetByID(name.Sym, out var symbol) && !symbol.Flags.HasFlag(SymbolFlags.Unused);
    }

    public bool IsNeeded => _names.Count > 0 || HoldsGenerated;

    /// <summary>Whether the functions the compiler adds to the top level are in the table as well.</summary>
    public bool HoldsGenerated { get; }

    public bool Contains(NameRef name) => _names.Contains(name.Sym);

    /// <summary>
    /// The local variables a top-level statement declares in the generated code. A plain variable is
    /// the last to move, as code reads and assigns it more often than it calls a function.
    /// </summary>
    private static IEnumerable<(NameRef Name, bool IsVariable)> DeclaredBy(Stmt statement)
    {
        var declaration = statement is ExportStmt export ? export.Declaration : statement;
        if (declaration is ImportStmt { IsTypeOnly: true } or ImportStmt { IsTypeImport: true }) return [];
        if (declaration is FunctionDecl && statement is not ExportStmt) return [];
        if (declaration is LocalDecl local && local.Variables.Any(variable => variable.IsClosed)) return [];

        return declaration is Decl or ImportStmt
            ? VariableUsage.NamesBoundBy(declaration).Select(name => (name, declaration is LocalDecl && statement is not ExportStmt))
            : [];
    }

    /// <summary>
    /// The parts of every function in <paramref name="node"/> that is not inside of another one. A
    /// <c>try</c> runs its blocks in functions of their own.
    /// </summary>
    private static IEnumerable<IEnumerable<Node>> OutermostFunctions(Node node)
    {
        var functions = NodeTree.FunctionsOf(node).ToList();
        if (node is TryStmt) return [NodeTree.Children(node)];
        if (functions.Count == 0) return NodeTree.Children(node).SelectMany(OutermostFunctions);

        return functions.Select(function => function.Parameters.Concat<Node>(function.Body).Concat(function.Return != null ? [function.Return] : []));
    }

    private static IEnumerable<SymID> NamesUsedBeneath(Node node) => NodeTree.Index(node).Values.SelectMany(VariableUsage.NamesUsedBy).Select(name => name.Sym);
}
