using Nebra.Compiler.Codegen;
using Nebra.Compiler.Declarations;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Reports what resolves in the sources and cannot be loaded from the output: imports of files the
/// build does not write or whose path <c>require</c> understands differently, and a
/// <c>runtime_global</c> nothing sets.
/// </summary>
public sealed class CheckModulesPass() : Pass(PassName, PassScope.PerBuild)
{
    public const string PassName = "CheckModules";

    public override bool Run(PassContext context)
    {
        var names = new ModuleNames(context);
        ReportUnreachableModules(context, names);
        ReportNameOfPackage(context, names);
        ReportRuntimeGlobal(context);
        ReportLostExports(context);
        return true;
    }

    /// <summary>
    /// Reports a file of the project that exports values and ends in a <c>return</c>, which gives
    /// importers something else. The REPL exports the declarations of its input itself.
    /// </summary>
    private static void ReportLostExports(PassContext context)
    {
        if (context.Config.ReplMode) return;

        foreach (var package in context.Pkgs)
        {
            foreach (var file in package.Files)
            {
                if (file.IsDeclarationFile || file.HasSyntaxErrors || file.Hir.Return is not { } returned || SourcePaths.IsInstalled(file.Filename ?? "")) continue;
                if (ModuleValues.ExportedBy(file, package).FirstOrDefault() is { } lost)
                    context.Diag.Report(returned.Span, DiagnosticCode.ErrReturnBesideExports, lost.Name);
            }
        }
    }

    private static void ReportUnreachableModules(PassContext context, ModuleNames names)
    {
        var layout = OutputLayout.Of(context);
        var config = context.Config;
        var splitsAtDots = config.Code.ImportStatement.StartsWith("require", StringComparison.Ordinal);
        var libraries = config.Code.Libs.Select(library => Path.Combine(config.ProjectRoot, library)).ToList();

        foreach (var (_, file, import, resolved, _) in ImportGraph.Of(context).Imports)
        {
            if (import.IsTypeImport || import.IsTypeOnly || layout.ModuleOf(file.Filename!) == null || resolved.RuntimeGlobal != null) continue;

            var path = names.PathOf(import, resolved, file.Filename!);
            if (IsHiddenByLibrary(context, path) && (resolved.Kind == ModuleKind.NebraSource || names.ShipsLuaOf(path)))
            {
                context.Diag.ReportWithHelp(import.Module.Span, DiagnosticCode.ErrModuleHiddenByLibrary, HelpFor(context, resolved, path), null, path);
                continue;
            }

            if (resolved is not { Kind: ModuleKind.NebraSource, FilePath: { } module }) continue;

            var written = layout.ModuleOf(module);
            if (written == null && !SourcePaths.IsInstalled(module) && !libraries.Any(library => SourcePaths.IsInside(module, library)))
                context.Diag.Report(import.Module.Span, DiagnosticCode.ErrModuleOutsideSource, import.Module.Name, config.Source);
            else if (splitsAtDots && (written ?? import.Module.Name).Contains('.'))
                context.Diag.Report(import.Module.Span, DiagnosticCode.WrnModuleNameWithDot, written ?? import.Module.Name);
        }
    }

    private static string HelpFor(PassContext context, ResolvedModule module, string path)
    {
        if (module.FilePath is { } file && SourcePaths.IsInstalled(file)) return "install the package under another name, by its key in [dependencies]";

        const string help = "rename the file or move it into a directory";
        return LuaLibraries.Answers(path, context.Config.Target) ? help : help + "; Nebra runs the code with Lua 5.4, whatever the target is";
    }

    /// <summary>Reports a package that other projects cannot import, since its name is that of a library of Lua.</summary>
    private static void ReportNameOfPackage(PassContext context, ModuleNames names)
    {
        var config = context.Config;
        var isPackage = config.Code.ImportPath == "package" || config.GenerateDeclarations;
        if (!isPackage || config.Name is not { } name || !string.IsNullOrWhiteSpace(config.RuntimeGlobal) || !IsHiddenByLibrary(context, name)) return;
        if (!config.SourceExists(names.RootModule)) return;

        context.Diag.ReportWithHelp(ConfigPlaces.Of(config, "name"), DiagnosticCode.ErrModuleHiddenByLibrary, "give the package another name", null, name);
    }

    private static bool IsHiddenByLibrary(PassContext context, string path)
    {
        var code = context.Config.Code;
        if (code.ImportExtension.Length > 0 || !LuaLibraries.AreAskedFirst(code.ImportStatement)) return false;

        return LuaLibraries.Answers(path, context.Config.Target)
            || OutputLayout.Of(context).IsRunHere && LuaLibraries.Answers(path, LuaVersion.Lua54);
    }

    /// <summary>Reports a <c>runtime_global</c> that stays unset, so every import of the package fails.</summary>
    private static void ReportRuntimeGlobal(PassContext context)
    {
        var config = context.Config;
        if (config.TypesOnly || string.IsNullOrWhiteSpace(config.RuntimeGlobal)) return;

        var root = new ModuleNames(context).RootModule;
        string? reason = null;
        if (!config.SourceExists(root))
            reason = $"there is no 'init.neb' in the source directory '{config.Source}'";
        else if (Find(context, root) is var (package, file) && (file.Hir.Return != null || !ModuleValues.ExportedBy(file, package).Any() && ModuleEmitter.DefaultExports(context, package, file).Count == 0))
            reason = file.Hir.Return != null ? "'init.neb' returns a value instead of exporting names" : "'init.neb' exports no value";

        if (reason != null) context.Diag.Report(ConfigPlaces.Of(config, "runtime_global"), DiagnosticCode.WrnRuntimeGlobalUnset, config.RuntimeGlobal, reason);
    }

    private static (PackageContext Package, PreparsedFile File)? Find(PassContext context, string path)
    {
        foreach (var package in context.Pkgs)
        {
            if (package.Files.Find(file => !string.IsNullOrEmpty(file.Filename) && SourcePaths.IsSame(file.Filename, path)) is { HasSyntaxErrors: false } file) return (package, file);
        }

        return null;
    }
}
