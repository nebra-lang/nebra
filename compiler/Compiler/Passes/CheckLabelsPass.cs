using Nebra.Compiler.Codegen;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Checks the labels of every function the way Lua does when it loads the generated code: a
/// <c>goto</c> reaches the labels of the blocks around it, but may not jump into the scope of a
/// local, and a label may not be declared twice.
/// </summary>
public sealed class CheckLabelsPass() : Pass(PassName, PassScope.PerFile)
{
    public const string PassName = "CheckLabels";

    /// <summary>
    /// A block on the way to a <c>goto</c>, with the statement of it that is or holds the
    /// <c>goto</c>. <paramref name="HidesLocals"/> tells whether the locals are out of scope at its
    /// end, which they are not where the condition of a <c>repeat</c> loop still sees them.
    /// </summary>
    private sealed record Block(List<Stmt> Statements, bool HidesLocals, Block? Parent)
    {
        public int Current { get; set; }

        public int IndexOf(string label) => Statements.FindIndex(statement => statement is LabelStmt declared && declared.Name.Name == label);

        /// <summary>Whether nothing but labels follows the statement at <paramref name="index"/>.</summary>
        public bool EndsAfter(int index) => HidesLocals && Statements.Skip(index).All(statement => statement is LabelStmt);
    }

    private PassContext _context = null!;

    public override bool Run(PassContext context)
    {
        if (context.File == null) return false;
        if (!LuaFeatureSet.For(context.Config.Target).HasGoto) return true;

        _context = context;
        CheckFunction(context.File.Hir.Body, context.File.Hir.Return);
        foreach (var node in NodeTree.Index(context.File.Hir).Values) CheckFunctionsOf(node);
        return true;
    }

    private void CheckFunctionsOf(Node node)
    {
        switch (node)
        {
            case FunctionDecl function:
                CheckFunction(function.Body, function.ReturnStmt);
                break;
            case LocalFunctionDecl function:
                CheckFunction(function.Body, function.ReturnStmt);
                break;
            case FunctionDefExpr function:
                CheckFunction(function.Body, function.ReturnStmt);
                break;
            case DeferStmt { Block: { } deferred }:
                CheckFunction(deferred);
                break;
            case ClassDecl declaration:
                foreach (var constructor in declaration.Constructors) CheckFunction(constructor.Body, constructor.ReturnStmt);
                foreach (var method in declaration.Methods) CheckFunction(method.Body, method.ReturnStmt);
                foreach (var accessor in declaration.Accessors) CheckFunction(accessor.Body, accessor.ReturnStmt);
                break;
            case InterfaceDecl declaration:
                foreach (var method in declaration.Methods.Where(method => method.IsDefault)) CheckFunction(method.Body!, method.ReturnStmt);
                break;
            case ExtendDecl extend:
                foreach (var method in extend.Methods) CheckFunction(method.Body, method.ReturnStmt);
                break;
        }
    }

    private void CheckFunction(List<Stmt> body, ReturnStmt? returnStatement = null) => CheckBlock(new Block(body, returnStatement == null, null));

    private void CheckBlock(Block block)
    {
        for (; block.Current < block.Statements.Count; block.Current++)
        {
            var statement = block.Statements[block.Current];
            if (statement is LabelStmt label) CheckDeclaration(label, block);
            if (statement is GotoStmt jump) CheckJump(jump, block);
            foreach (var nested in BlocksOf(statement)) CheckBlock(new Block(nested, statement is not RepeatStmt, block));
        }
    }

    private static IEnumerable<List<Stmt>> BlocksOf(Stmt statement) => statement switch
    {
        DoBlockStmt block => [block.Body],
        WhileStmt loop => [loop.Body],
        RepeatStmt loop => [loop.Body],
        NumericForStmt loop => [loop.Body],
        GenericForStmt loop => [loop.Body],
        IfStmt branch => [branch.Body, .. branch.ElseIfs.Select(clause => clause.Body), .. branch.ElseBody is { } otherwise ? [otherwise] : (List<Stmt>[])[]],
        MatchStmt match => match.Arms.Select(arm => arm.Body),
        TryStmt tryStatement => tryStatement.Blocks,
        _ => [],
    };

    /// <summary>
    /// Reports a label its block declares already. Lua 5.4 does not let a block inside of one take
    /// the name of a label of the block around it either.
    /// </summary>
    private void CheckDeclaration(LabelStmt label, Block block)
    {
        var name = label.Name.Name;
        for (var enclosing = block; enclosing != null; enclosing = _context.Config.Target == LuaVersion.Lua54 ? enclosing.Parent : null)
        {
            var first = enclosing.IndexOf(name);
            if (first < 0 || first >= enclosing.Current) continue;

            _context.Diag.ReportWithHelp(label.Span, DiagnosticCode.ErrRedeclaration,
                $"the first declaration is in line {enclosing.Statements[first].Span.StartLn}", null, $"::{name}::");
            return;
        }
    }

    private void CheckJump(GotoStmt jump, Block block)
    {
        var name = jump.LabelName.Name;
        for (var enclosing = block; enclosing != null; enclosing = enclosing.Parent)
        {
            var target = enclosing.IndexOf(name);
            if (target < 0) continue;

            if (target < enclosing.Current || enclosing.EndsAfter(target)) return;
            var skipped = enclosing.Statements.Skip(enclosing.Current + 1).Take(target - enclosing.Current - 1).SelectMany(LocalsOf).FirstOrDefault();
            if (skipped != null) _context.Diag.Report(jump.Span, DiagnosticCode.ErrGotoIntoLocal, name, skipped.Name);
            return;
        }

        _context.Diag.ReportWithHelp(jump.LabelName.Span, DiagnosticCode.ErrUndeclaredSymbol,
            "a 'goto' only reaches the labels of its own block and the blocks around it in the same function", null, $"::{name}::");
    }

    private static IEnumerable<NameRef> LocalsOf(Stmt statement) => (statement is ExportStmt export ? export.Declaration : statement) switch
    {
        FunctionDecl when statement is not ExportStmt => [],
        Decl or ImportStmt => VariableUsage.NamesBoundBy(statement is ExportStmt exported ? exported.Declaration : statement),
        _ => [],
    };
}
