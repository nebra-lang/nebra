using Nebra.IR;

namespace Nebra.LPS;

/// <summary>
/// Tells whether loading a module does anything besides declaring what it exports, which decides
/// whether an import of it can be dropped or moved.
/// </summary>
public static class ModuleEffects
{
    /// <summary>
    /// Whether the module <paramref name="specifier"/> names in <paramref name="importer"/> only
    /// declares things. False for one whose source is not at hand, such as an installed package.
    /// </summary>
    public static bool LoadsSilently(AnalysisResult importer, string specifier)
    {
        return !ReflectionUse.IsPossible(importer) && LoadsSilently(importer, specifier, []);
    }

    private static bool LoadsSilently(AnalysisResult importer, string specifier, HashSet<string> visited)
    {
        var path = ImportEdits.Resolve(importer.FilePath, specifier, ImportEdits.SourceRoot(importer));
        if (path == null || path.EndsWith(".d.neb", StringComparison.OrdinalIgnoreCase)) return false;
        if (!visited.Add(path)) return true;
        if (importer.Snapshot.GetResult(path) is not { } module || module.Hir.Return != null) return false;

        var order = new EvaluationOrder(module);
        return module.Hir.Body.All(statement => IsSilent(statement, module, order, visited));
    }

    private static bool IsSilent(Stmt statement, AnalysisResult module, EvaluationOrder order, HashSet<string> visited)
    {
        return statement switch
        {
            ExportStmt { Declaration: FunctionDecl { Annotations.Count: 0 } } => true,
            ExportStmt export => IsSilent(export.Declaration, module, order, visited),
            ImportStmt import => import.IsTypeImport || import.IsTypeOnly || LoadsSilently(module, import.Module.Name, visited),
            LocalFunctionDecl function => function.Annotations.Count == 0,
            LocalDecl local => local.Annotations.Count == 0 && local.Values.All(value => IsSilent(value, order)),
            InterfaceDecl declaration => declaration.Annotations.Count == 0,
            EnumDecl declaration => declaration.Annotations.Count == 0,
            ClassDecl declaration => IsSilent(declaration, module, order),
            _ => false
        };
    }

    private static bool IsSilent(ClassDecl declaration, AnalysisResult module, EvaluationOrder order)
    {
        var hasAnnotations = declaration.Annotations.Count > 0
            || declaration.Fields.Any(field => field.Annotations.Count > 0)
            || declaration.Methods.Any(method => method.Annotations.Count > 0);
        var hasSourceBase = declaration.BaseClass == null
            || module.Syms.GetByID(declaration.BaseClass.Sym, out var symbol) && module.Types.GetByID(symbol.Type, out var type) && type is ClassType { IsCompiledFromSource: true };
        return !hasAnnotations && hasSourceBase
            && declaration.Fields.All(field => !field.IsStatic || field.DefaultValue == null || IsSilent(field.DefaultValue, order));
    }

    private static bool IsSilent(Expr value, EvaluationOrder order)
    {
        return value switch
        {
            FunctionDefExpr => true,
            TableConstructorExpr table => table.Fields.All(field => (field.Key == null || order.IsSettled(field.Key)) && IsSilent(field.Value, order)),
            _ => order.IsSettled(value)
        };
    }
}
