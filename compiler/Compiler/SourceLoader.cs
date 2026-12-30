using Antlr4.Runtime;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.Doc;
using Nebra.IR;

namespace Nebra.Compiler;

/// <summary>
/// Turns the text of a source or declaration file into its IR and reports its syntax errors. Every
/// file of a build goes through here, whether it was handed to the compiler, found through an
/// import or loaded as a declaration library.
/// </summary>
internal static class SourceLoader
{
    /// <summary>
    /// Reads <paramref name="source"/>, or returns null when its syntax errors leave nothing to work
    /// with. A file read again in the same build, because an import leads to it, does not report
    /// its errors a second time.
    /// </summary>
    public static PreparsedFile? Load(string? filename, string source, IDAlloc<NodeID> nodes, DiagnosticsBag diagnostics, Config config)
    {
        var errors = new DiagnosticsBag();
        var script = Lower(filename, source, nodes, errors, config);
        if (script != null && PreparsedFile.IsDeclarationPath(filename)) DeclarationFileCheck.Apply(script, errors);
        if (errors.Diagnostics.Count > 0 && !IsReported(diagnostics, filename)) diagnostics.AddRange(errors);

        if (script == null)
        {
            if (!diagnostics.HasErrors) diagnostics.Report(TextSpan.Empty, DiagnosticCode.ErrPreparsingFailed);
            return null;
        }

        DocBinder.Bind(script, source);
        return new PreparsedFile(filename, source) { Hir = script, HasSyntaxErrors = errors.HasErrors };
    }

    private static bool IsReported(DiagnosticsBag diagnostics, string? filename)
    {
        return !string.IsNullOrEmpty(filename) && diagnostics.Diagnostics.Any(diagnostic => diagnostic.Span.File == filename);
    }

    /// <summary>
    /// Error recovery can leave a tree with parts missing. When lowering such a tree fails, the
    /// syntax error behind it is recorded already, so the failure itself is not passed on.
    /// </summary>
    private static IRScript? Lower(string? filename, string source, IDAlloc<NodeID> nodes, DiagnosticsBag errors, Config config)
    {
        var tree = Parse(filename, source, errors);
        try
        {
            return new IRVisitor(filename, nodes, errors, config).Visit(tree) as IRScript;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Parses <paramref name="source"/>, or reuses the tree of an identical text that parsed
    /// without an error before.
    /// </summary>
    private static NebraParser.ScriptContext Parse(string? filename, string source, DiagnosticsBag errors)
    {
        if (ParseTreeCache.TryGetClean(source, out var cached)) return cached;

        var lexer = new NebraLexer(new AntlrInputStream(source));
        lexer.RemoveErrorListeners();
        lexer.AddErrorListener(new DiagnosticsSymbolErrorListener(errors, filename));
        var parser = new NebraParser(new CommonTokenStream(lexer));
        parser.RemoveErrorListeners();
        parser.AddErrorListener(new DiagnosticsTokenErrorListener(errors, filename));

        var tree = parser.script();
        ParseTreeCache.Add(source, tree, errors.Diagnostics.Count > 0);
        return tree;
    }
}
