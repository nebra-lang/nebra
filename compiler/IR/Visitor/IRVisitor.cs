using Antlr4.Runtime;
using Antlr4.Runtime.Tree;
using Nebra.Compiler;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.Syntax;

namespace Nebra.IR;

internal partial class IRVisitor(string? filename, IDAlloc<NodeID> nodeAlloc, DiagnosticsBag diag, Config? config = null) : NebraBaseVisitor<Node>
{
    private readonly Config _config = config ?? new Config();

    private int _depth;

    private int _functionDepth;

    private readonly List<NestedImport> _nestedImports = [];

    /// <summary>Whether the code of an interpolated string has a syntax error, which the parser of the file does not see.</summary>
    public bool HasSyntaxErrors { get; private set; }

    /// <summary>Visits <paramref name="tree"/>, which may be nested only as deep as the passes can follow.</summary>
    public override Node Visit(IParseTree tree)
    {
        Descend(1, tree as ParserRuleContext);
        var node = base.Visit(tree);
        _depth--;
        return node;
    }

    private void Descend(int levels, ParserRuleContext? context)
    {
        _depth += levels;
        if (_depth > DeepStack.MaxDepth) throw new NestingException(SpanOfMissing(context));
    }

    public override Node VisitScript(NebraParser.ScriptContext context)
    {
        var (body, ret) = VisitBlockContent(context.block());
        return new IRScript(NewNodeID, SpanFromCtx(context))
        {
            Body = body,
            Return = ret,
            NestedImports = _nestedImports
        };
    }
}
