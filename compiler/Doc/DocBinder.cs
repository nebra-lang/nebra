using Nebra.IR;

namespace Nebra.Doc;

/// <summary>
/// Walks an <see cref="IRScript"/> and attaches a <see cref="DocComment"/> to
/// each declaration that has a LuaCATS-style comment immediately above it.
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
            if (declaration != null) BindDeclaration(declaration, comments, statement.Span.StartLn);
        }

        script.Doc = ModuleDoc(script, comments);
    }

    private sealed record Comments(string[] Lines, IReadOnlySet<string> KnownTypes)
    {
        public DocComment? Above(int line) => DocCommentParser.ExtractAt(Lines, line, KnownTypes);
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

    private static void BindDeclaration(Decl declaration, Comments comments, int line)
    {
        declaration.Doc = comments.Above(line);

        switch (declaration)
        {
            case ClassDecl type:
                foreach (var constructor in type.Constructors) constructor.Doc = comments.Above(constructor.Span.StartLn);
                foreach (var field in type.Fields) field.Doc = comments.Above(field.Span.StartLn);
                foreach (var method in type.Methods) method.Doc = comments.Above(method.Span.StartLn);
                foreach (var accessor in type.Accessors) accessor.Doc = comments.Above(accessor.Span.StartLn);
                break;
            case InterfaceDecl type:
                foreach (var field in type.Fields) field.Doc = comments.Above(field.Span.StartLn);
                foreach (var method in type.Methods) method.Doc = comments.Above(method.Span.StartLn);
                break;
            case EnumDecl enumeration:
                foreach (var member in enumeration.Members) member.Doc = comments.Above(member.Span.StartLn);
                break;
            case ExtendDecl extension:
                foreach (var method in extension.Methods) method.Doc = comments.Above(method.Span.StartLn);
                break;
            case DeclareModuleDecl module:
                foreach (var member in module.Members) BindDeclaration(member, comments, member.Span.StartLn);
                break;
        }
    }
}
