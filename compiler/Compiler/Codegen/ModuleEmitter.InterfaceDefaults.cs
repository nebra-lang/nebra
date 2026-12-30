using Nebra.Compiler.Annotations;
using Nebra.Compiler.Declarations;
using Nebra.IR;

namespace Nebra.Compiler.Codegen;

internal sealed partial class ModuleEmitter
{
    /// <summary>A default method an interface of this file offers, under the name it is exported by.</summary>
    private readonly record struct DefaultExport(string Name, InterfaceMethodNode Method);

    /// <summary>
    /// The name a module exports the default <paramref name="method"/> of an interface by, for
    /// classes elsewhere that cannot hold a copy of its body.
    /// </summary>
    public static string DefaultExportName(string interfaceName, string method) => $"__default_{interfaceName}_{method}";

    /// <summary>
    /// The default methods the module exports beside the names the source does: those of its
    /// exported interfaces and of the interfaces of the file these extend, which classes in other
    /// files take over. A body is left out when every such class can copy it.
    /// </summary>
    private List<DefaultExport> DefaultExports(List<Stmt> statements)
    {
        var declared = statements.Select(statement => (statement as ExportStmt)?.Declaration ?? statement).OfType<InterfaceDecl>()
            .Where(declaration => !declaration.IsDeclare && declaration.Methods.Any(method => method.IsDefault))
            .ToList();
        if (declared.Count == 0) return [];

        var offered = statements.OfType<ExportStmt>().Select(export => export.Declaration).OfType<InterfaceDecl>()
            .Select(declaration => TryResolveType<InterfaceType>(declaration.Name, out var type) ? type : null).OfType<InterfaceType>()
            .SelectMany(type => IR.Type.BaseInterfacesOf(type).Append(type))
            .Select(type => type.Definition.DeclaredAt)
            .ToHashSet();
        return declared.Where(declaration => offered.Contains(declaration.Name))
            .SelectMany(declaration => declaration.Methods
                .Where(method => method.IsDefault && (ctx.Config.GenerateDeclarations || !StandsAlone(file, method)))
                .Select(method => new DefaultExport(DefaultExportName(declaration.Name.Name, method.Name.Name), method)))
            .DistinctBy(export => export.Name)
            .ToList();
    }

    private void EmitDefaultExports()
    {
        foreach (var export in _defaultExports)
        {
            EmitFunction($"local function {_gen.InternalName(export.Name)}", export.Method.Parameters, export.Method.Body!, export.Method.ReturnStmt,
                export.Method.IsAsync, hasSelf: true);
        }
    }

    /// <summary>
    /// Gives a class a default method of an interface: a copy of its body, or, when the body needs
    /// something of the file it stands in or is compiled elsewhere, a call of the function the
    /// module of the interface exports. The module is loaded with the first call, as the two may
    /// import one another.
    /// </summary>
    private void EmitDefaultMethod(EmittedClass current, string method, InterfaceMethodNode node)
    {
        if (ExportedDefaultOf(current, method, node) is not var (module, name))
        {
            EmitFunction($"function {current.Name}:{method}", node.Parameters, node.Body ?? [], node.ReturnStmt, node.IsAsync);
            return;
        }

        _gen.WriteStatement($"function {current.Name}:{method}(...) return {_gen.ImportExpression(module)}.{name}(self, ...) end");
    }

    private (string Module, string Name)? ExportedDefaultOf(EmittedClass current, string method, InterfaceMethodNode node)
    {
        var declaringFile = node.Name.Span.File;
        if (declaringFile == file.Filename) return null;

        if (BuiltinAnnotations.ExtractCompiled(node.Annotations) is { } compiled)
        {
            var module = ctx.Pkgs.SelectMany(package => package.Files).Where(candidate => candidate.Filename == declaringFile)
                .SelectMany(candidate => candidate.Hir.Body).OfType<DeclareModuleDecl>()
                .FirstOrDefault(candidate => candidate.Members.OfType<InterfaceDecl>().Any(declaration => declaration.Methods.Contains(node)));
            return module == null ? null : (module.ModuleName.Name, compiled);
        }

        if (ctx.Pkgs.SelectMany(package => package.Files).FirstOrDefault(candidate => candidate.Filename == declaringFile) is not { } source) return null;
        if (StandsAlone(source, node) || new ModuleNames(ctx).PathOf(declaringFile, file.Filename!) is not { } path) return null;

        var owner = IR.Type.ImplementedInterfaces(current.Type!).FirstOrDefault(implemented => implemented.DefaultMethodNodes.GetValueOrDefault(method) == node);
        return owner == null ? null : (path, DefaultExportName(owner.Name, method));
    }

    /// <summary>
    /// Whether the body of a default method can be written into another file: it mentions no name
    /// its own file binds, and uses no extension, whose functions are bound there as well.
    /// </summary>
    private static bool StandsAlone(PreparsedFile source, InterfaceMethodNode method)
    {
        var body = method.ReturnStmt != null ? method.Body!.Append(method.ReturnStmt) : method.Body!;
        if (body.SelectMany(statement => NodeTree.Index(statement).Values).Any(UsesExtension)) return false;

        var bound = source.Hir.Body.Select(statement => (statement as ExportStmt)?.Declaration ?? statement)
            .SelectMany(VariableUsage.NamesBoundBy).Select(name => name.Name).ToHashSet(StringComparer.Ordinal);
        var lines = source.Content.Split('\n').Skip(method.Span.StartLn - 1).Take(method.Span.EndLn - method.Span.StartLn + 1);
        return !Identifier().Matches(string.Join('\n', lines)).Any(match => bound.Contains(match.Value));
    }

    private static bool UsesExtension(Node node) => node is BinaryExpr { Extension: not null } or UnaryExpr { Extension: not null }
        or DotAccessExpr { Extension: not null } or IndexAccessExpr { Extension: not null } or FunctionCallExpr { Extension: not null }
        or MethodCallExpr { Extension: not null };
}
