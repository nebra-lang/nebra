using Nebra.Compiler.Codegen;
using Nebra.IR;

namespace Nebra.Compiler;

/// <summary>What a module exports that exists at runtime, as opposed to types and declarations.</summary>
internal static class ModuleValues
{
    /// <summary>The names <paramref name="file"/> exports a value under, each where it is written. The kinds of re-exported names are known once imports are resolved.</summary>
    public static IEnumerable<NameRef> ExportedBy(PreparsedFile file, PackageContext package) =>
        file.Hir.Body.SelectMany(statement => statement switch
        {
            ExtendDecl { IsExported: true, IsDeclare: false } extend => extend.Methods.Select(member => member.Name),
            ExportStmt { Declaration: InterfaceDecl { IsDeclare: false } contract } when contract.Methods.Exists(method => method.IsDefault && !ModuleEmitter.StandsAlone(file, method)) => [contract.Name],
            _ => ExportedBy(statement, package),
        });

    /// <summary>The names <paramref name="statement"/> exports a value under, apart from those the compiler adds for extensions and default methods.</summary>
    public static IEnumerable<NameRef> ExportedBy(Stmt statement, PackageContext package) => statement switch
    {
        ImportStmt { IsReExport: true } reExport => reExport.Specifiers
            .Where(specifier => !IsCompileTimeOnly(specifier, package))
            .Select(specifier => specifier.Alias ?? specifier.Name),
        ExportStmt { Declaration: FunctionDecl { NamePath: [var name, ..] } } => [name],
        ExportStmt { Declaration: LocalFunctionDecl function } => [function.Name],
        ExportStmt { Declaration: LocalDecl local } => local.Variables.Select(variable => variable.Name),
        ExportStmt { Declaration: EnumDecl { IsDeclare: false } enumeration } => [enumeration.Name],
        ExportStmt { Declaration: ClassDecl { IsDeclare: false } declaration } => [declaration.Name],
        _ => [],
    };

    /// <summary>
    /// Whether an imported name exists only at compile time. An interface has no runtime
    /// representation, so binding it would read a field the exporting module never wrote, and in a
    /// module that exports nothing else <c>require</c> returns <c>true</c> and the read fails
    /// outright. The module is still loaded, so its side effects are unaffected.
    /// </summary>
    public static bool IsCompileTimeOnly(ImportSpecifier specifier, PackageContext package)
    {
        return IsInterface(specifier.Name) || (specifier.Alias != null && IsInterface(specifier.Alias));

        bool IsInterface(NameRef name) =>
            package.Syms.GetByID(name.Sym, out var symbol) && (symbol.ImportedKind ?? symbol.Kind) == SymbolKind.Interface;
    }
}
