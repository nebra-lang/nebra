using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Codegen;

internal sealed partial class ModuleEmitter
{
    private ILookup<string, NameRef>? _declaredByName;

    /// <summary>The variables of the file by the names they carry in the generated code.</summary>
    private ILookup<string, NameRef> DeclaredByName => _declaredByName ??= _usage.Declared.ToLookup(EmittedName, StringComparer.Ordinal);

    /// <summary>
    /// Renames the variables that hide what the generated code refers to where the source does not:
    /// the class or enum a type test names, which no variable hides in the source, the enum of a
    /// member written without it, and what the default method of an interface uses, which is copied
    /// to where a class implementing it stands.
    /// </summary>
    private void RenameHidingVariables()
    {
        var needed = _usage.TestedTypes.Concat(_usage.Classes.SelectMany(NamesOfDefaults))
            .Concat(_usage.HostEnums.Select(enumeration => ImportOf(enumeration) ?? new NameRef(enumeration.Name, TextSpan.Empty)))
            .ToLookup(EmittedName, name => name.Sym, StringComparer.Ordinal);
        foreach (var hiding in needed.SelectMany(names => DeclaredByName[names.Key].Where(name => !names.Contains(name.Sym))).ToList()) RenameVariable(hiding);
        _declaredByName = null;
    }

    /// <summary>The name the file imports an enum of the host under, if it does.</summary>
    private NameRef? ImportOf(EnumType enumeration) =>
        file.Hir.Body.OfType<ImportStmt>().Where(import => !import.IsTypeOnly && !import.IsTypeImport).SelectMany(VariableUsage.NamesBoundBy).FirstOrDefault(name => TryResolveType<EnumType>(name, out var type) && type == enumeration);

    /// <summary>The table of an enum of the host, whose values are only known at runtime.</summary>
    private string HostEnumTable(EnumType enumeration)
    {
        if (ImportOf(enumeration) is { } name) return ResolveName(name);
        return ModuleOf(enumeration) is { } module ? $"{Loaded(module)}.{enumeration.Name}" : enumeration.Name;
    }

    /// <summary>
    /// The path of the module an enum of the host belongs to, as an import of the file writes it, or as it is declared
    /// where the file imports nothing from it. <c>null</c> for a global.
    /// </summary>
    private string? ModuleOf(EnumType enumeration)
    {
        foreach (var import in file.Hir.Body.OfType<ImportStmt>())
        {
            if (ResolvedImport(import) is { } resolved && Declares((IEnumerable<Node>?)resolved.DeclareModule?.Members ?? resolved.File?.Hir.Body))
                return _names.PathOf(import, resolved, file.Filename!);
        }

        return ctx.Pkgs.SelectMany(package => package.Files).SelectMany(source => source.Hir.Body).OfType<DeclareModuleDecl>()
            .FirstOrDefault(module => Declares(module.Members))?.ModuleName.Name;

        bool Declares(IEnumerable<Node>? statements) => statements?.Any(statement => statement switch
        {
            DeclareModuleDecl module => Declares(module.Members),
            ExportStmt export => Declares([export.Declaration]),
            EnumDecl declaration => declaration.Name.Sym == enumeration.DeclaredAt?.Sym,
            _ => false,
        }) == true;
    }

    /// <summary>
    /// Renames the parameters and variables inside of a class that are named like the class or its
    /// base class, which the code generated for its constructors and <c>super</c> calls refers to.
    /// </summary>
    private void RenameNamesHidingClass(EmittedClass current)
    {
        var hiding = DeclaredByName[current.Name].Where(name => name.Sym != current.Declaration.Name.Sym)
            .Concat(current.BaseName == null ? [] : DeclaredByName[current.BaseName].Where(name => name.Sym != current.Declaration.BaseClass!.Sym))
            .Select(name => name.Sym)
            .ToHashSet();
        if (hiding.Count == 0) return;

        foreach (var name in NodeTree.Index(current.Declaration).Values.SelectMany(VariableUsage.NamesBoundBy).Where(name => hiding.Contains(name.Sym))) RenameVariable(name);
    }

    private void RenameVariable(NameRef name)
    {
        var isGlobal = pkg.Syms.GetByID(name.Sym, out var symbol) && (symbol.Flags & (SymbolFlags.Global | SymbolFlags.External)) != 0;
        if (!isGlobal && !_renamed.ContainsKey(name.Sym)) _renamed[name.Sym] = _gen.FreshName(EmittedName(name) + "_");
    }

    /// <summary>The names the default methods <paramref name="declaration"/> takes over from its interfaces refer to, without the variables of their own.</summary>
    private IEnumerable<NameRef> NamesOfDefaults(ClassDecl declaration) => CopiedDefaults(declaration).SelectMany(method =>
    {
        var nodes = NodesOf(method);
        var own = nodes.SelectMany(VariableUsage.NamesBoundBy).Select(name => name.Sym).ToHashSet();
        return nodes.SelectMany(VariableUsage.NamesUsedBy).Where(name => !own.Contains(name.Sym) && name.Name != "self");
    });

    /// <summary>The default methods whose bodies are written into <paramref name="declaration"/>.</summary>
    private IEnumerable<InterfaceMethodNode> CopiedDefaults(ClassDecl declaration) =>
        TryResolveType<ClassType>(declaration.Name, out var type)
            ? type.InheritedDefaults.Where(inherited => ExportedDefaultOf(inherited) == null).Select(inherited => inherited.Method)
            : [];

    private static List<Node> NodesOf(InterfaceMethodNode method) => [.. NodeTree.Children(method).SelectMany(node => NodeTree.Index(node).Values)];
}
