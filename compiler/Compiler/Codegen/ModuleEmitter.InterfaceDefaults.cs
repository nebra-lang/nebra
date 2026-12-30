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
    /// classes elsewhere that cannot hold a copy of its body. Overloads after the first are
    /// numbered in the order the interface declares <paramref name="methods"/> in.
    /// </summary>
    public static string DefaultExportName(string interfaceName, IEnumerable<InterfaceMethodNode> methods, InterfaceMethodNode method)
    {
        var position = methods.Where(candidate => candidate.Name.Name == method.Name.Name).ToList().IndexOf(method);
        return $"__default_{interfaceName}_{method.Name.Name}" + (position > 0 ? $"_{position + 1}" : "");
    }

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
                .Select(method => new DefaultExport(DefaultExportName(declaration.Name.Name, declaration.Methods, method), method)))
            .DistinctBy(export => export.Name)
            .ToList();
    }

    private void EmitDefaultExports()
    {
        foreach (var export in _defaultExports)
        {
            EmitFunction($"local function {_gen.InternalName(export.Name)}", export.Method.Parameters, export.Method.Body!, export.Method.ReturnStmt,
                export.Method.IsAsync, hasSelf: export.Method.IsMethod);
        }
    }

    /// <summary>
    /// Gives a class a default method of an interface under <paramref name="name"/>: a copy of its
    /// body, or, when the body needs something of the file it stands in or is compiled elsewhere, a
    /// call of the function the module of the interface exports. The module is loaded with the
    /// first call, as the two may import one another.
    /// </summary>
    private void EmitDefaultMethod(EmittedClass current, InheritedDefault inherited, string name)
    {
        var node = inherited.Method;
        var separator = inherited.IsStatic ? "." : ":";
        if (ExportedDefaultOf(inherited) is not var (module, exported))
        {
            AsWrittenIn(node.Name.Span.File, () =>
                EmitFunction($"function {current.Name}{separator}{name}", node.Parameters, node.Body ?? [], node.ReturnStmt, node.IsAsync));
            return;
        }

        var arguments = inherited.IsStatic ? "..." : "self, ...";
        var loaded = _gen.ImportExpression(module);
        _gen.WriteStatement($"function {current.Name}{separator}{name}(...) return {(IsCall(loaded) ? loaded : $"({loaded})")}.{exported}({arguments}) end");
    }

    /// <summary>
    /// Writes code copied from <paramref name="source"/>, which counts and joins text the way its
    /// author does. That differs from this file when it belongs to an installed package.
    /// </summary>
    private void AsWrittenIn(string? source, Action write)
    {
        var author = PackageSettings.Of(ctx.Cache, ctx.Config).For(source);
        var (indexBase, folder) = (_gen.IndexBase, _folder);
        _gen.IndexBase = author.Code.IndexBase;
        _folder = new ConstantFolder(LuaFeatureSet.For(ctx.Config.Target), LuaGenerator.ConcatOperator(author));
        write();
        (_gen.IndexBase, _folder) = (indexBase, folder);
    }

    private (string Module, string Name)? ExportedDefaultOf(InheritedDefault inherited)
    {
        var node = inherited.Method;
        var declaringFile = node.Name.Span.File;
        if (declaringFile == null || declaringFile == file.Filename) return null;

        if (BuiltinAnnotations.ExtractCompiled(node.Annotations) is { } compiled)
        {
            var module = ctx.Pkgs.SelectMany(package => package.Files).Where(candidate => candidate.Filename == declaringFile)
                .SelectMany(candidate => candidate.Hir.Body).OfType<DeclareModuleDecl>()
                .FirstOrDefault(candidate => candidate.Members.OfType<InterfaceDecl>().Any(declaration => declaration.Methods.Contains(node)));
            return module == null ? null : (_names.PathOfDeclared(module.ModuleName.Name), compiled);
        }

        if (ctx.Pkgs.SelectMany(package => package.Files).FirstOrDefault(candidate => candidate.Filename == declaringFile) is not { } source) return null;
        if (StandsAlone(source, node) || _names.PathOf(declaringFile, file.Filename!) is not { } path) return null;

        return (path, DefaultExportName(inherited.Contract.Name, inherited.Contract.MethodOverloadNodes[node.Name.Name], node));
    }

    /// <summary>
    /// Whether the body of a default method can be written into another file: it mentions no name
    /// its own file binds, and uses no extension, whose functions are bound there as well.
    /// </summary>
    public static bool StandsAlone(PreparsedFile source, InterfaceMethodNode method)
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
