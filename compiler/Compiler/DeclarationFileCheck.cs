using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler;

/// <summary>
/// Keeps code out of <c>.d.neb</c> files. No Lua is written for them, so a function with a body or a
/// variable with a value would type-check everywhere and be missing at runtime.
/// </summary>
internal static class DeclarationFileCheck
{
    /// <summary>
    /// Reports every statement of <paramref name="script"/> that is code and takes it out, so
    /// nothing that follows from it is reported on top.
    /// </summary>
    public static void Apply(IRScript script, DiagnosticsBag diagnostics)
    {
        foreach (var statement in script.Body.Where(IsCode)) Report(statement, diagnostics);
        script.Body.RemoveAll(IsCode);

        if (script.Return != null) Report(script.Return, diagnostics);
        script.Return = null;

        foreach (var method in script.Body.Select(Declared).OfType<InterfaceDecl>().SelectMany(declaration => declaration.Methods))
        {
            if (method.Body == null) continue;
            diagnostics.ReportWithHelp(method.Name.Span, DiagnosticCode.ErrUnexpectedToken, "leave the body out, only its signature belongs here", null,
                $"a declaration file cannot hold the default body of `{method.Name.Name}`");
        }
    }

    private static Stmt Declared(Stmt statement) => statement is ExportStmt export ? export.Declaration : statement;

    private static bool IsCode(Stmt statement) => Declared(statement) switch
    {
        ImportStmt or DeclareFunctionDecl or DeclareVariableDecl or DeclareModuleDecl or InterfaceDecl => false,
        ClassDecl declaration => !declaration.IsDeclare,
        EnumDecl declaration => !declaration.IsDeclare,
        ExtendDecl declaration => !declaration.IsDeclare,
        _ => true,
    };

    private static void Report(Stmt statement, DiagnosticsBag diagnostics)
    {
        var span = statement.Span;
        var start = new TextSpan(span.File, span.StartLn, span.StartCol, span.StartLn, span.StartCol);
        diagnostics.ReportWithHelp(start, DiagnosticCode.ErrUnexpectedToken, Help(Declared(statement)), null,
            "a declaration file holds no code, nothing of it exists at runtime");
    }

    private static string Help(Stmt statement) => statement switch
    {
        FunctionDecl or LocalFunctionDecl => "write `declare function` with the signature only, or move the function to a `.neb` file",
        LocalDecl => "write `declare` with the name and its type, or move the variable to a `.neb` file",
        ClassDecl => "write `declare class` with the signatures only, or move the class to a `.neb` file",
        EnumDecl => "write `declare enum`, or move the enum to a `.neb` file",
        ExtendDecl => "declare the extension in the `declare module` of its module, or move it to a `.neb` file",
        _ => "move it to a `.neb` file",
    };
}
