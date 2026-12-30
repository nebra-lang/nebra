using Nebra.Compiler.Codegen;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Reports a function with more local variables at once than Lua allows. The top level of a file has
/// no such limit, see <see cref="ModuleTable"/>.
/// </summary>
public sealed class CheckLocalsPass() : Pass(PassName, PassScope.PerFile)
{
    public const string PassName = "CheckLocals";

    private const int MostLocals = 200;

    private PassContext _context = null!;
    private bool _isReported;

    public override bool Run(PassContext context)
    {
        if (context.File == null) return false;

        _context = context;
        foreach (var node in NodeTree.Index(context.File.Hir).Values)
        {
            foreach (var function in NodeTree.FunctionsOf(node)) Check(function);
        }

        return true;
    }

    private void Check(FunctionParts function)
    {
        if (function.Body.Count == 0) return;

        _isReported = false;
        CheckBlock(function.Body, function.Parameters.Count(parameter => !parameter.IsVararg));
    }

    private void CheckBlock(List<Stmt> statements, int active)
    {
        foreach (var statement in statements)
        {
            foreach (var name in DeclaredBy(statement))
            {
                active++;
                if (active <= MostLocals || _isReported) continue;

                _isReported = true;
                _context.Diag.Report(name.Span, DiagnosticCode.ErrTooManyLocals, $"'{name.Name}'");
            }

            foreach (var block in NodeTree.BlocksOf(statement)) CheckBlock(block, active);
        }
    }

    private static IEnumerable<NameRef> DeclaredBy(Stmt statement) =>
        statement is LocalDecl or LocalFunctionDecl ? VariableUsage.NamesBoundBy(statement) : [];
}
