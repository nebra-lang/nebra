using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.Doc;
using Nebra.IR;
using Nebra.Syntax;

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
        var hasSyntaxErrors = false;
        var script = DeepStack.Run(() => Lower(filename, source, nodes, errors, config, out hasSyntaxErrors));
        if (script != null && PreparsedFile.IsDeclarationPath(filename)) DeclarationFileCheck.Apply(script, errors);
        if (errors.Diagnostics.Count > 0 && !IsReported(diagnostics, filename)) Report(errors, diagnostics, hasSyntaxErrors);
        if (script == null) return null;

        DocBinder.Bind(script, source);
        return new PreparsedFile(filename, source) { Hir = script, HasSyntaxErrors = hasSyntaxErrors, Settings = config };
    }

    /// <summary>Passes the errors on. Beside a syntax error those about the meaning of the code may be about what the parser made of it.</summary>
    private static void Report(DiagnosticsBag errors, DiagnosticsBag diagnostics, bool hasSyntaxErrors)
    {
        foreach (var error in errors.Diagnostics)
        {
            if (!hasSyntaxErrors || error.Category is not (DiagnosticCategory.Semantic or DiagnosticCategory.Type)) diagnostics.Add(error);
        }
    }

    private static bool IsReported(DiagnosticsBag diagnostics, string? filename)
    {
        return !string.IsNullOrEmpty(filename) && diagnostics.Diagnostics.Any(diagnostic => diagnostic.Span.File == filename);
    }

    /// <summary>
    /// Error recovery can leave a tree with parts missing. When lowering such a tree fails, the
    /// syntax error behind it is recorded already, so the failure itself is not passed on.
    /// </summary>
    private static IRScript? Lower(string? filename, string source, IDAlloc<NodeID> nodes, DiagnosticsBag errors, Config config, out bool hasSyntaxErrors)
    {
        hasSyntaxErrors = true;
        try
        {
            var tree = Parse(filename, source, errors);
            var visitor = new IRVisitor(filename, nodes, errors, config);
            var isParsed = !errors.HasErrors;
            var script = visitor.Visit(tree) as IRScript;
            hasSyntaxErrors = !isParsed || visitor.HasSyntaxErrors;
            return script;
        }
        catch (NestingException exception)
        {
            var span = exception.Span;
            errors.Report(new TextSpan(filename, span.StartLn, span.StartCol, span.EndLn, span.EndCol), DiagnosticCode.ErrNestedTooDeeply);
        }
        catch (Exception)
        {
            if (!errors.HasErrors) errors.Report(new TextSpan(filename, 1, 1, 1, 1), DiagnosticCode.ErrPreparsingFailed);
        }

        return null;
    }

    /// <summary>
    /// Parses <paramref name="source"/>, or reuses the tree of an identical text that parsed
    /// without an error before.
    /// </summary>
    private static NebraParser.ScriptContext Parse(string? filename, string source, DiagnosticsBag diagnostics)
    {
        if (ParseTreeCache.TryGetClean(source, out var cached)) return cached;

        var tree = SourceParser.ParseFile(source, filename, diagnostics, out var hasErrors);
        ParseTreeCache.Add(source, tree, hasErrors);
        return tree;
    }
}
