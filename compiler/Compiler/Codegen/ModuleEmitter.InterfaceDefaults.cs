using Nebra.Compiler.Annotations;
using Nebra.Compiler.Declarations;
using Nebra.Compiler.Passes;
using Nebra.IR;

namespace Nebra.Compiler.Codegen;

internal sealed partial class ModuleEmitter
{
    /// <summary>A default method an interface of this file offers, under the name it is exported by.</summary>
    internal readonly record struct DefaultExport(string Name, InterfaceMethodNode Method);

    /// <summary>
    /// The default methods the module in <paramref name="source"/> exports beside the names it writes: those of its
    /// exported interfaces and of the interfaces of the file these extend, which classes in other
    /// files take over. A body is left out when every such class can copy it.
    /// </summary>
    internal static List<DefaultExport> DefaultExports(PassContext ctx, PackageContext package, PreparsedFile source)
    {
        var statements = source.Hir.Body;
        var declared = statements.Select(statement => (statement as ExportStmt)?.Declaration ?? statement).OfType<InterfaceDecl>()
            .Where(declaration => !declaration.IsDeclare && declaration.Methods.Any(method => method.IsDefault))
            .ToList();
        if (declared.Count == 0) return [];

        var offered = statements.OfType<ExportStmt>().Select(export => export.Declaration).OfType<InterfaceDecl>()
            .Select(declaration => package.Syms.GetByID(declaration.Name.Sym, out var symbol) && ctx.Types.GetByID(symbol.Type, out var type) ? type : null).OfType<InterfaceType>()
            .SelectMany(type => IR.Type.BaseInterfacesOf(type).Append(type))
            .Select(type => type.Definition.DeclaredAt)
            .ToHashSet();
        return declared.Where(declaration => offered.Contains(declaration.Name))
            .SelectMany(declaration => declaration.Methods
                .Where(method => method.IsDefault && (ctx.Config.GenerateDeclarations || !StandsAlone(source, method)))
                .Select(method => new DefaultExport(DefaultExportNames.Of(source, method), method)))
            .ToList();
    }

    private void EmitDefaultExports()
    {
        foreach (var export in _defaultExports)
        {
            EmitFunction((_table.HoldsGenerated ? "function " : "local function ") + Generated(_gen.InternalName(export.Name)), export.Method.Parameters, export.Method.Body!, export.Method.ReturnStmt,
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
            AsWrittenIn(node, () => EmitFunction($"function {current.Name}{separator}{name}", node.Parameters, node.Body ?? [], node.ReturnStmt, node.IsAsync));
            return;
        }

        var arguments = inherited.IsStatic ? "..." : "self, ...";
        var function = DefaultInGlobal(node.Name.Span.File!, module, exported) ?? $"{Loaded(module)}.{exported}";
        _gen.WriteStatement($"function {current.Name}{separator}{name}(...) return {function}({arguments}) end");
    }

    /// <summary>
    /// Writes code copied from <paramref name="method"/>. Its variables are those of the file it stands in, it counts and
    /// joins text the way its author does, which differs when that file belongs to an installed package, and its lines
    /// are none of this file.
    /// </summary>
    private void AsWrittenIn(InterfaceMethodNode method, Action write)
    {
        if (method.Name.Span.File is not { } source || source == file.Filename)
        {
            write();
            return;
        }

        var author = PackageSettings.Of(ctx.Cache, ctx.Config).For(source);
        var state = (_gen.IndexBase, _folder, _usage, pkg, _declaredByName);
        _gen.IndexBase = author.Code.IndexBase;
        _folder = new ConstantFolder(LuaFeatureSet.For(ctx.Config.Target), LuaGenerator.ConcatOperator(author));
        pkg = ctx.Pkgs.FirstOrDefault(package => package.Files.Any(candidate => candidate.Filename == source)) ?? pkg;
        _usage = new VariableUsage(pkg, method);
        _declaredByName = null;
        _gen.WithoutSourceLines(write);
        (_gen.IndexBase, _folder, _usage, pkg, _declaredByName) = state;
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

        return (path, DefaultExportNames.Of(source, node));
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
        or DotAccessExpr { Extension: not null } or IndexAccessExpr { Extension: not null } or IndexAccessExpr { Setter: not null } or FunctionCallExpr { Extension: not null }
        or MethodCallExpr { Extension: not null };
}
