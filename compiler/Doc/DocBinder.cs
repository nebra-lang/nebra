using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Doc;

/// <summary>
/// Walks an <see cref="IRScript"/> and attaches a <see cref="DocComment"/> to
/// each declaration that has a LuaCATS-style comment immediately above it. Of several in one line
/// it is the first one, as it is the one directly below the comment.
/// Runs once per file right after preparse; subsequent passes (LSP, doc-site,
/// DeclGen) read <c>Decl.Doc</c> directly without touching the source again.
/// </summary>
public static class DocBinder
{
    public static void Bind(IRScript script, string source)
    {
        if (!source.Contains("---", StringComparison.Ordinal) && !source.Contains("--[[", StringComparison.Ordinal)) return;

        var comments = new Comments(source.Split('\n'), DocTypeNames.In(script));
        foreach (var statement in script.Body)
        {
            var declaration = statement as Decl ?? (statement as ExportStmt)?.Declaration;
            if (declaration != null) BindDeclaration(declaration, comments, statement.Span);
        }

        script.Doc = ModuleDoc(script, comments);
    }

    private sealed record Comments(string[] Lines, IReadOnlySet<string> KnownTypes)
    {
        public DocComment? Of(TextSpan declaration) => DocCommentParser.ExtractFor(Lines, declaration, KnownTypes);
    }

    /// <summary>
    /// The comment at the top of the file, unless it documents the declaration right below it. A
    /// local variable there, such as the <c>local M = {}</c> of a Lua module, stands for the module.
    /// </summary>
    private static DocComment? ModuleDoc(IRScript script, Comments comments)
    {
        if (DocCommentParser.ExtractFirst(comments.Lines, comments.KnownTypes) is not { } first) return null;

        var below = script.Body.FirstOrDefault();
        var isAttached = below is ExportStmt or (Decl and not LocalDecl) && IsDirectlyBelow(below, first.NextLine, comments.Lines);
        return isAttached ? null : first.Doc;
    }

    private static bool IsDirectlyBelow(Stmt statement, int line, string[] lines)
    {
        while (line < statement.Span.StartLn && lines[line - 1].TrimStart().StartsWith('@')) line++;
        return line == statement.Span.StartLn;
    }

    private static void BindDeclaration(Decl declaration, Comments comments, TextSpan span)
    {
        declaration.Doc = comments.Of(span);

        switch (declaration)
        {
            case ClassDecl type:
                foreach (var constructor in type.Constructors) constructor.Doc = comments.Of(constructor.Span);
                foreach (var field in type.Fields) field.Doc = comments.Of(field.Span);
                foreach (var method in type.Methods) method.Doc = comments.Of(method.Span);
                foreach (var accessor in type.Accessors) accessor.Doc = comments.Of(accessor.Span);
                break;
            case InterfaceDecl type:
                foreach (var field in type.Fields) field.Doc = comments.Of(field.Span);
                foreach (var method in type.Methods) method.Doc = comments.Of(method.Span);
                break;
            case EnumDecl enumeration:
                foreach (var member in enumeration.Members) member.Doc = comments.Of(member.Span);
                break;
            case ExtendDecl extension:
                foreach (var method in extension.Methods) method.Doc = comments.Of(method.Span);
                break;
            case DeclareModuleDecl module:
                foreach (var member in module.Members) BindDeclaration(member, comments, member.Span);
                break;
        }
    }
}
