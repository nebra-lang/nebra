using Nebra.Compiler;
using Nebra.Diagnostics;
using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

using Diagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using DiagnosticCode = Nebra.Diagnostics.DiagnosticCode;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;
using Type = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>
/// Fixes for diagnostics whose correction is unambiguous: a missing <c>mut</c>, <c>override</c>
/// or <c>abstract</c>, a misplaced one, a <c>.</c> that has to be a <c>:</c>, a possibly-nil
/// value, a name another module does not export, an annotation that disagrees with its value.
/// </summary>
public static class QuickFixes
{
    /// <summary>The tokens a <c>(</c> behind them does not call, as no value ends with them.</summary>
    private static readonly HashSet<int> EndsStatement =
    [
        NebraLexer.SEMI, NebraLexer.DO, NebraLexer.THEN, NebraLexer.ELSE, NebraLexer.REPEAT, NebraLexer.END, NebraLexer.BREAK, NebraLexer.NIL, NebraLexer.TRUE, NebraLexer.FALSE,
        NebraLexer.INT, NebraLexer.HEX, NebraLexer.FLOAT, NebraLexer.HEX_FLOAT
    ];

    public static IEnumerable<CodeAction> For(AnalysisResult result, WorkspaceSnapshot workspace, Diagnostic diagnostic)
    {
        return diagnostic.Code?.String switch
        {
            nameof(DiagnosticCode.ErrAssignToImmutable) => MakeMutable(result, diagnostic),
            nameof(DiagnosticCode.WarnMissingShadowOverride) => AddOverride(result, diagnostic),
            nameof(DiagnosticCode.ErrOverrideNoParent) => RemoveOverride(result, diagnostic),
            nameof(DiagnosticCode.ErrAbstractInNonAbstractClass) => MakeClassAbstract(result, diagnostic),
            nameof(DiagnosticCode.ErrInstanceMethodNeedsColon) => UseColon(result, diagnostic),
            nameof(DiagnosticCode.ErrInterfaceMethodNeedsColon) => UseColon(result, diagnostic),
            nameof(DiagnosticCode.ErrPossiblyNil) => GuardNil(result, diagnostic),
            nameof(DiagnosticCode.ErrSymbolNotExported) => ExportDeclaration(result, workspace, diagnostic),
            nameof(DiagnosticCode.ErrTypeMismatch) => ChangeAnnotation(result, diagnostic),
            _ => []
        };
    }

    private static IEnumerable<CodeAction> MakeMutable(AnalysisResult result, Diagnostic diagnostic)
    {
        var name = NodeFinder.FindNameRef(result.Hir, diagnostic.Range.Start.Line + 1, diagnostic.Range.Start.Character + 1);
        if (name == null || !result.Snapshot.TryGetSymbol(name.Sym, out var symbol) || symbol.Flags.HasFlag(SymbolFlags.Const)) yield break;
        if (!result.Snapshot.TryGetNode(symbol.DeclaringNode, out var node, out var file) || node is not LocalDecl { IsMutable: false } local) yield break;
        if (!string.Equals(file, result.FilePath, SourcePaths.Comparison)) yield break;

        if (WordsOf(result, local.Span).Find(token => token.Type == NebraLexer.LOCAL) is not { } keyword) yield break;

        yield return Fix($"Make '{symbol.Name}' mutable", diagnostic, new SourceEdit(result).Insert(keyword.End, " mut"));
    }

    /// <summary>Behind <c>protected</c> and <c>static</c> and in front of <c>async</c>, the one place the grammar has for it.</summary>
    private static IEnumerable<CodeAction> AddOverride(AnalysisResult result, Diagnostic diagnostic)
    {
        if (MemberAt(result, diagnostic) is not { } method) yield break;

        var words = WordsOf(result, method.Span);
        if (words.Find(token => token.Type is not (NebraLexer.LOCAL or NebraLexer.PROTECTED or NebraLexer.STATIC)) is not { } next) yield break;

        yield return Fix("Mark the method 'override'", diagnostic, new SourceEdit(result).Insert(next.Start, "override "));
    }

    private static IEnumerable<CodeAction> RemoveOverride(AnalysisResult result, Diagnostic diagnostic)
    {
        if (MemberAt(result, diagnostic) is not { } member) yield break;
        if (WordsOf(result, member.Span).Find(token => token.Type == NebraLexer.OVERRIDE) is not { } keyword) yield break;

        var end = keyword.End;
        while (char.IsWhiteSpace(result.SourceText[end])) end++;
        yield return Fix("Remove 'override'", diagnostic, new SourceEdit(result).Remove(keyword.Start, end));
    }

    /// <summary>Not offered for a <c>sealed</c> class, which nothing could extend to implement the method.</summary>
    private static IEnumerable<CodeAction> MakeClassAbstract(AnalysisResult result, Diagnostic diagnostic)
    {
        if (MemberAt(result, diagnostic) is not { Owner: { IsSealed: false } owner }) yield break;
        if (WordsOf(result, owner.Span).Find(token => token.Type == NebraLexer.CLASS) is not { } keyword) yield break;

        yield return Fix($"Make '{owner.Name.Name}' abstract", diagnostic, new SourceEdit(result).Insert(keyword.Start, "abstract "));
    }

    /// <summary>A receiver written as the first argument, as <c>value.method(value)</c> has it, is passed by the <c>:</c> then.</summary>
    private static IEnumerable<CodeAction> UseColon(AnalysisResult result, Diagnostic diagnostic)
    {
        var access = Nodes(result).OfType<DotAccessExpr>().FirstOrDefault(dot => StartsAt(dot.Span, diagnostic.Range.Start));
        if (access == null || access.IsOptional) yield break;

        var name = SourceText.Range(result.SourceText, access.FieldName.Span).Start;
        var dot = SourceTokens.Of(result).LastOrDefault(token => token.End <= name && !token.IsComment);
        if (dot?.Type != NebraLexer.DOT) yield break;

        var edit = new SourceEdit(result).Replace(dot.Start, dot.End, ":");
        var call = Nodes(result).OfType<FunctionCallExpr>().FirstOrDefault(candidate => ReferenceEquals(candidate.Callee, access));
        if (call?.Arguments is [var receiver, ..] && SourceText.Slice(result.SourceText, receiver.Span) == SourceText.Slice(result.SourceText, access.Object.Span))
        {
            var (start, end) = SourceText.Range(result.SourceText, receiver.Span);
            edit.Remove(start, call.Arguments.Count > 1 ? SourceText.Range(result.SourceText, call.Arguments[1].Span).Start : end);
        }

        yield return Fix("Call the method with ':'", diagnostic, edit);
    }

    /// <summary>
    /// Offers optional access before a <c>.</c> where the value is read, and a non-nil assertion.
    /// The assertion is an expression rather than a prefix, so it has to be parenthesised before a
    /// member access, and a statement starting with it must not call what stands in front of it.
    /// </summary>
    private static IEnumerable<CodeAction> GuardNil(AnalysisResult result, Diagnostic diagnostic)
    {
        var end = diagnostic.Range.End;
        var offset = SourceText.Offset(result.SourceText, end.Line + 1, end.Character + 1);
        var next = offset < result.SourceText.Length ? result.SourceText[offset] : '\0';

        var optional = new SourceEdit(result).Insert(offset, "?");
        if (next == '.' && EditCheck.NewErrors(result, optional)?.Any(error => error.Category == DiagnosticCategory.Syntax) == false)
        {
            yield return Fix("Access it with '?.'", diagnostic, optional);
        }

        var asserted = new SourceEdit(result);
        if (next is '.' or ':' or '[')
        {
            var start = SourceText.Offset(result.SourceText, diagnostic.Range.Start.Line + 1, diagnostic.Range.Start.Character + 1);
            asserted.Insert(start, WouldContinueStatement(result, start) ? ";(" : "(").Insert(offset, "!)");
        }
        else asserted.Insert(offset, "!");

        yield return Fix("Assert that it is not nil with '!'", diagnostic, asserted);
    }

    /// <summary>Whether a <c>(</c> written at <paramref name="offset"/>, where a statement starts, would call the end of the statement in front of it.</summary>
    private static bool WouldContinueStatement(AnalysisResult result, int offset)
    {
        if (!Nodes(result).OfType<Stmt>().Any(statement => SourceText.Range(result.SourceText, statement.Span).Start == offset)) return false;

        var previous = SourceTokens.Of(result).LastOrDefault(token => token.End <= offset && !token.IsComment);
        return previous != null && !EndsStatement.Contains(previous.Type);
    }

    private static IEnumerable<CodeAction> ExportDeclaration(AnalysisResult result, WorkspaceSnapshot workspace, Diagnostic diagnostic)
    {
        var import = result.Hir.Imports.FirstOrDefault(statement => SourceText.Contains(statement.Span, diagnostic.Range.Start));
        var specifier = import?.Specifiers.FirstOrDefault(candidate => SourceText.Contains(candidate.Span, diagnostic.Range.Start));
        if (import == null || specifier == null) yield break;

        var target = ImportEdits.Resolve(result.FilePath, import.Module.Name, ImportEdits.SourceRoot(result));
        var module = target == null ? null : workspace.GetResult(target);
        var declaration = module?.Hir.Body.FirstOrDefault(statement => Declares(statement, specifier.Name.Name));
        if (module == null || declaration == null || WordsOf(module, declaration.Span) is not [var first, ..]) yield break;

        yield return new CodeAction
        {
            Title = $"Export '{specifier.Name.Name}' from '{import.Module.Name}'",
            Kind = CodeActionKind.QuickFix,
            Diagnostics = new Container<Diagnostic>(diagnostic),
            IsPreferred = true,
            Edit = new SourceEdit(module).Insert(first.Start, "export ").ToWorkspaceEdit()
        };
    }

    /// <summary>
    /// Offers the type of the value, imported when another file declares it, or the annotated type
    /// with a <c>?</c> when the value is nil.
    /// </summary>
    private static IEnumerable<CodeAction> ChangeAnnotation(AnalysisResult result, Diagnostic diagnostic)
    {
        var (local, variable) = Nodes(result).OfType<LocalDecl>()
            .SelectMany(local => local.Variables, (local, variable) => (local, variable))
            .FirstOrDefault(candidate => candidate.variable.TypeAnnotation != null && StartsAt(candidate.variable.Span, diagnostic.Range.Start));
        if (variable == null || AssignedType(result, local, local.Variables.IndexOf(variable)) is not { } type) yield break;

        var annotation = SourceText.Range(result.SourceText, variable.TypeAnnotation!.Span);
        var declared = result.Syms.GetByID(variable.Name.Sym, out var symbol) && result.Types.GetByID(symbol.Type, out var annotated) ? annotated : null;
        var written = type.Kind != TypeKind.PrimitiveNil ? TypeSyntax.Of(type)
            : declared != null ? Type.Grouped(declared, result.SourceText[annotation.Start..annotation.End]) + "?" : null;
        if (written == null) yield break;

        var edit = new SourceEdit(result).Replace(annotation.Start, annotation.End, written);
        ImportEdits.AddTypes(edit, result, [type]);
        if (EditCheck.NewErrors(result, edit)?.Any(error => error.Code is DiagnosticCode.ErrUndeclaredSymbol or DiagnosticCode.ErrSymbolNotExported) != false) yield break;

        yield return Fix($"Change the annotation to '{written}'", diagnostic, edit);
    }

    /// <summary>The type of the value the local at <paramref name="index"/> gets, which may be one of several a call returns.</summary>
    private static Type? AssignedType(AnalysisResult result, LocalDecl local, int index)
    {
        if (local.Values.Count == 0) return null;

        var last = local.Values.Count - 1;
        if (!result.Types.GetByID(local.Values[Math.Min(index, last)].Type, out var type)) return null;
        if (type is not TupleType tuple) return index <= last ? type : null;
        return tuple.Fields.ElementAtOrDefault(Math.Max(index - last, 0))?.Type;
    }

    private static bool Declares(Stmt statement, string name)
    {
        return statement switch
        {
            LocalDecl local => local.Variables.Any(variable => variable.Name.Name == name),
            LocalFunctionDecl function => function.Name.Name == name,
            FunctionDecl { NamePath.Count: 1, MethodName: null } function => function.NamePath[0].Name == name,
            ClassDecl classDecl => classDecl.Name.Name == name,
            InterfaceDecl interfaceDecl => interfaceDecl.Name.Name == name,
            EnumDecl enumDecl => enumDecl.Name.Name == name,
            _ => false
        };
    }

    /// <summary>
    /// The code of a declaration behind its annotations, whose arguments may hold any word themselves
    /// as comments and texts do.
    /// </summary>
    private static List<SourceToken> WordsOf(AnalysisResult result, TextSpan declaration)
    {
        var (start, end) = SourceText.Range(result.SourceText, declaration);
        var tokens = SourceTokens.Of(result).Where(token => token.Start >= start && token.End <= end && !token.IsComment).ToList();

        var first = 0;
        while (first < tokens.Count && tokens[first].Type == NebraLexer.AT) first = AfterAnnotation(tokens, first);
        return tokens[Math.Min(first, tokens.Count)..];
    }

    private static int AfterAnnotation(List<SourceToken> tokens, int start)
    {
        var next = start + 2;
        if (next >= tokens.Count || tokens[next].Type != NebraLexer.LPAREN) return next;

        var depth = 0;
        do
        {
            if (tokens[next].Type == NebraLexer.LPAREN) depth++;
            if (tokens[next].Type == NebraLexer.RPAREN) depth--;
            next++;
        }
        while (depth > 0 && next < tokens.Count);

        return next;
    }

    /// <summary>The class member a diagnostic is reported on, with the class declaring it.</summary>
    private static (TextSpan Span, ClassDecl Owner)? MemberAt(AnalysisResult result, Diagnostic diagnostic)
    {
        foreach (var classDecl in Nodes(result).OfType<ClassDecl>())
        {
            foreach (var method in classDecl.Methods)
                if (StartsAt(method.Span, diagnostic.Range.Start)) return (method.Span, classDecl);

            foreach (var accessor in classDecl.Accessors)
                if (StartsAt(accessor.Span, diagnostic.Range.Start)) return (accessor.Span, classDecl);
        }

        return null;
    }

    private static IEnumerable<Node> Nodes(AnalysisResult result) => NodeFinder.BuildNodeRegistry(result.Hir).Values;

    private static bool StartsAt(TextSpan span, Position position)
    {
        return span.StartLn - 1 == position.Line && span.StartCol - 1 == position.Character;
    }

    private static CodeAction Fix(string title, Diagnostic diagnostic, SourceEdit edit)
    {
        return new CodeAction
        {
            Title = title,
            Kind = CodeActionKind.QuickFix,
            Diagnostics = new Container<Diagnostic>(diagnostic),
            Edit = edit.ToWorkspaceEdit()
        };
    }
}
