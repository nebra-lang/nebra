using Nebra.Compiler.Codegen;
using Nebra.Configuration;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Finds the local functions and variables nothing refers to, which <c>strip_unused</c> leaves out
/// of the generated code. A declaration counts as used once code that runs refers to it, so
/// functions that only call each other are unused together. Imports are not looked at here: the code
/// generator knows the names it wrote.
/// </summary>
public sealed class DetectUnusedPass() : Pass(PassName, PassScope.PerBuild)
{
    public const string PassName = "DetectUnused";

    public override bool Run(PassContext context)
    {
        if (!context.Config.Code.StripUnused) return true;

        var files = context.Pkgs
            .SelectMany(package => package.Files.Where(file => !file.IsDeclarationFile).Select(file => (Package: package, Script: file.Hir, Nodes: NodeTree.Index(file.Hir).Values)))
            .ToList();
        var isInspected = ReflectionRegistry.IsRecorded(context.Config, [])
            && files.Any(file => ReflectLibrary.IsUsedBy(file.Nodes, file.Package));
        var features = LuaFeatureSet.For(context.Config.Target);
        foreach (var file in files) new Search(file.Package, features, isInspected).Run(file.Script, file.Nodes);
        return true;
    }

    /// <summary>
    /// The search of one file. <paramref name="isInspected"/> tells that code of the build may find
    /// the top-level declarations by reflection.
    /// </summary>
    private sealed class Search(PackageContext package, LuaFeatureSet features, bool isInspected)
    {
        private readonly HashSet<SymID> _used = [];
        private readonly Dictionary<SymID, Stmt> _unreached = [];
        private readonly HashSet<string> _overloaded = new(StringComparer.Ordinal);

        public void Run(IRScript script, IEnumerable<Node> nodes)
        {
            _overloaded.UnionWith(nodes.OfType<LocalFunctionDecl>()
                .GroupBy(function => function.Name.Name).Where(group => group.Count() > 1).Select(group => group.Key));

            foreach (var statement in script.Body) Visit(statement, isTopLevel: true);
            if (script.Return != null) Visit(script.Return);

            foreach (var symbol in _unreached.Keys)
            {
                if (package.Syms.GetByID(symbol, out var unused)) unused.Flags |= SymbolFlags.Unused;
            }
        }

        private void Visit(Node node, bool isTopLevel = false)
        {
            if (node is Stmt statement && NamesIfRemovable(statement, isTopLevel) is { } names && !names.Any(name => _used.Contains(name.Sym)))
            {
                foreach (var name in names) _unreached[name.Sym] = statement;
                return;
            }

            foreach (var name in VariableUsage.NamesUsedBy(node)) Use(name);
            foreach (var child in NodeTree.Children(node is ExportStmt export ? export.Declaration : node)) Visit(child);
        }

        private void Use(NameRef name)
        {
            if (!_used.Add(name.Sym) || !_unreached.TryGetValue(name.Sym, out var declaration)) return;

            foreach (var declared in VariableUsage.NamesBoundBy(declaration)) _unreached.Remove(declared.Sym);
            foreach (var child in NodeTree.Children(declaration)) Visit(child);
        }

        /// <summary>The names <paramref name="statement"/> declares, if leaving it out changes nothing but that they are missing.</summary>
        private List<NameRef>? NamesIfRemovable(Stmt statement, bool isTopLevel)
        {
            var (isRemovable, annotations) = statement switch
            {
                LocalFunctionDecl function => (!_overloaded.Contains(function.Name.Name), function.Annotations),
                LocalDecl local => (local.Values.All(HasNoEffect) && !local.Variables.Any(variable => variable.IsClosed), local.Annotations),
                _ => (false, []),
            };
            if (!isRemovable || annotations.Count > 0 || (isTopLevel && isInspected)) return null;

            var names = VariableUsage.NamesBoundBy(statement).ToList();
            return names.All(name => name.Sym != SymID.Invalid && !LuaEnvironment.IsVariable(name.Name, features)) ? names : null;
        }

        /// <summary>Whether evaluating <paramref name="expression"/> neither runs other code nor can fail.</summary>
        private static bool HasNoEffect(Expr expression) => expression switch
        {
            NilLiteralExpr or BoolLiteralExpr or NumberLiteralExpr or StringLiteralExpr or VarargExpr or NameExpr or FunctionDefExpr => true,
            ParenExpr paren => HasNoEffect(paren.Inner),
            TypeCastExpr cast => HasNoEffect(cast.Inner),
            NonNilAssertExpr assertion => HasNoEffect(assertion.Inner),
            UnaryExpr { Op: UnaryOp.LogicalNot } negation => HasNoEffect(negation.Operand),
            UnaryExpr { Operand: NumberLiteralExpr } => true,
            BinaryExpr { Op: BinaryOp.And or BinaryOp.Or or BinaryOp.NilCoalesce } binary => HasNoEffect(binary.Left) && HasNoEffect(binary.Right),
            TableConstructorExpr table => table.Fields.All(field => HasNoEffect(field.Value) && field.Key is null or NumberLiteralExpr or StringLiteralExpr or NameExpr { EnumMember: not null }),
            _ => false,
        };
    }
}
