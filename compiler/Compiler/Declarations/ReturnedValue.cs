using Nebra.Compiler.Annotations;
using Nebra.Compiler.Passes;
using Nebra.IR;

namespace Nebra.Compiler.Declarations;

/// <summary>The value a module returns instead of exporting names, which a generated declaration describes by one marked member.</summary>
internal static class ReturnedValue
{
    /// <summary>The name of the member describing what <paramref name="module"/> returns, or <c>null</c> for a table with its members.</summary>
    public static string? NameIn(DeclareModuleDecl module) => BuiltinAnnotations.ExtractCompiled(module.Annotations, BuiltinAnnotations.Returned);

    /// <summary>Whether <paramref name="member"/> describes what <paramref name="module"/> returns, so it is no export.</summary>
    public static bool IsIn(DeclareModuleDecl module, Decl member) =>
        NameIn(module) is { } name && ResolveImportsPass.DeclaredNames(member).Any(declared => declared.Name == name);

    /// <summary>The declarations at the top of <paramref name="file"/> whose name it returns: a type, a function with its overloads or a variable.</summary>
    public static List<Decl> DeclarationsOf(PreparsedFile file) =>
        file.IsDeclarationFile || file.Hir.Return is not { Values: [NameExpr { Name: var returned }, ..] } ? [] : DeclarationsOf(file, returned);

    /// <summary>The declarations at the top of <paramref name="file"/> that <paramref name="returned"/> stands for at its end.</summary>
    public static List<Decl> DeclarationsOf(PreparsedFile file, NameRef returned)
    {
        var declarations = file.Hir.Body.Select(statement => (statement as ExportStmt)?.Declaration ?? statement as Decl).OfType<Decl>()
            .Where(declaration => declaration is not FunctionDecl { NamePath.Count: > 1 } and not FunctionDecl { MethodName: not null } and not LocalDecl { Variables.Count: > 1 })
            .Where(declaration => ResolveImportsPass.DeclaredNames(declaration).Any(declared => declared.Name == returned.Name))
            .ToList();
        return declarations.OfType<LocalDecl>().LastOrDefault() is { } variable ? [variable] : declarations;
    }
}
