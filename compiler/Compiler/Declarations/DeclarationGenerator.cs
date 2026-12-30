using System.Text;
using Nebra.Compiler.Passes;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Declarations;

/// <summary>A type declaration with the place it is written in.</summary>
/// <param name="Module">The <c>declare module</c> holding it, if any.</param>
/// <param name="IsShared">Whether importing its module gives the type.</param>
internal sealed record TypeHome(Decl Declaration, PackageContext Package, PreparsedFile File, DeclareModuleDecl? Module, bool IsShared);

/// <summary>
/// Writes the declarations of a library: one <c>declare module</c> for every file with what it
/// exports, under the name other projects import it by. A type that is mentioned without being
/// exported is declared as well, marked <c>local</c>, so every type reads the same as in the
/// sources. The text depends on the sources alone, not on the order they are read in.
/// </summary>
internal sealed class DeclarationGenerator
{
    private readonly PassContext _context;
    private readonly ModuleNames _names;
    private readonly Dictionary<NameRef, TypeHome> _homes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PreparsedFile, DeclarationBlock> _files = [];
    private readonly Dictionary<string, DeclarationBlock> _declaredModules = new(StringComparer.Ordinal);
    private readonly Queue<Action> _pending = new();
    private readonly DeclarationBlock _globals;
    private readonly HashSet<PreparsedFile> _importedDeclarations;

    public DeclarationGenerator(PassContext context)
    {
        _context = context;
        _names = new ModuleNames(context);
        _globals = new DeclarationBlock(context, this, null);
        _importedDeclarations = ImportGraph.Of(context).Imports
            .Where(import => import.DeclaredModule == null && import.Module.File is { IsDeclarationFile: true })
            .Select(import => import.Module.File!)
            .ToHashSet();
        foreach (var package in context.Pkgs)
        {
            foreach (var file in package.Files) CollectTypes(package, file);
        }
    }

    /// <summary>The declarations of the project, or <c>null</c> when none of its files exports anything.</summary>
    public string? Generate()
    {
        var modules = _context.Pkgs
            .SelectMany(package => package.Files.Select(file => (Package: package, File: file)))
            .Where(module => IsModule(module.File))
            .DistinctBy(module => module.File)
            .OrderBy(module => module.File.Filename, StringComparer.Ordinal)
            .ToList();
        foreach (var (_, file) in modules) _files[file] = new DeclarationBlock(_context, this, _names.Of(file.Filename!));
        foreach (var (_, file) in modules) _files[file].Reserve([.. DeclarationBlock.ExportsOf(file), .. ReturnedValue.DeclarationsOf(file)]);
        foreach (var (package, file) in modules) _files[file].WriteExports(package, file);
        while (_pending.TryDequeue(out var write)) write();

        var blocks = _files.Values.Concat(_declaredModules.Values).ToList();
        if (_globals.IsEmpty && blocks.All(block => block.IsEmpty)) return null;

        var text = new StringBuilder(_globals.Text());
        foreach (var block in blocks.DistinctBy(block => block.Name).OrderBy(block => block.Name, StringComparer.Ordinal))
        {
            if (text.Length > 0) text.Append('\n');
            text.Append(block.Text());
        }

        return text.ToString();
    }

    /// <summary>
    /// The name <paramref name="type"/> has in <paramref name="block"/>, with whatever it takes to
    /// know it there: an import, or the declaration of a type its module keeps to itself. A type
    /// another package keeps to itself is declared here as well, marked with the module it is from.
    /// </summary>
    public string NameIn(DeclarationBlock block, NameRef? declaredAt, string name)
    {
        if (declaredAt == null || HomeOf(declaredAt) is not { } home) return name;
        if (BlockOf(home) is { } owner)
        {
            if ((!home.IsShared || owner == _globals) && owner.AddHidden(declaredAt)) _pending.Enqueue(() => owner.WriteHidden(home));
            return owner == block || owner == _globals ? owner.NameOf(declaredAt) : block.Import(owner.Name!, owner.NameOf(declaredAt), declaredAt);
        }

        var module = home.Module?.ModuleName.Name ?? (home.File.IsDeclarationFile && home.IsShared ? null : _names.Of(home.File.Filename!));
        if (home.IsShared) return module != null ? block.Import(module, name, declaredAt) : name;

        if (module == null || block == _globals) return "any";

        if (block.AddHidden(declaredAt)) _pending.Enqueue(() => block.WriteHidden(home, module));
        return block.NameOf(declaredAt);
    }

    /// <summary>The name to import the module of a re-export by, as other projects see it.</summary>
    public string ModuleOf(ImportStmt import)
    {
        if (ImportGraph.Of(_context).Imports.FirstOrDefault(candidate => candidate.Import == import) is not { Module.File: { } source } resolved)
            return import.Module.Name;

        if (resolved.DeclaredModule is { } module)
        {
            if (IsOwn(source)) DeclaredBlock(module);
            return module.ModuleName.Name;
        }

        return _files.GetValueOrDefault(source)?.Name ?? _names.Of(source.Filename!) ?? import.Module.Name;
    }

    private bool IsModule(PreparsedFile file)
    {
        if (string.IsNullOrEmpty(file.Filename) || !IsBelow(file.Filename, _context.Config.Source)) return false;

        return !file.IsDeclarationFile || _importedDeclarations.Contains(file);
    }

    private bool IsOwn(PreparsedFile file) => IsBelow(file.Filename, "") && !IsBelow(file.Filename, PackageManager.InstalledPackages.ModulesDirName);

    private bool IsBelow(string? file, string directory)
    {
        if (string.IsNullOrEmpty(file) || !Path.IsPathRooted(file)) return false;

        var relative = Path.GetRelativePath(Path.GetFullPath(Path.Combine(_context.Config.ProjectRoot, directory)), Path.GetFullPath(file));
        return !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }

    private DeclarationBlock? BlockOf(TypeHome home)
    {
        if (_files.TryGetValue(home.File, out var block)) return block;
        if (!IsOwn(home.File)) return null;

        return home.Module != null ? DeclaredBlock(home.Module) : home.File.IsDeclarationFile ? _globals : null;
    }

    /// <summary>
    /// The block for a module this project declares for Lua written by others. It is part of the
    /// output only when an export leads to it.
    /// </summary>
    private DeclarationBlock DeclaredBlock(DeclareModuleDecl module)
    {
        var name = module.ModuleName.Name;
        if (_declaredModules.TryGetValue(name, out var block)) return block;

        block = _declaredModules[name] = new DeclarationBlock(_context, this, name);
        foreach (var package in _context.Pkgs)
        {
            foreach (var part in package.Files.Where(IsOwn).SelectMany(file => file.Hir.Body).OfType<DeclareModuleDecl>().Where(part => part.ModuleName.Name == name))
                block.Reserve(part.Members.Concat<Stmt>(part.Imports));
        }

        _pending.Enqueue(() =>
        {
            foreach (var package in _context.Pkgs)
            {
                foreach (var file in package.Files.Where(IsOwn))
                {
                    foreach (var part in file.Hir.Body.OfType<DeclareModuleDecl>().Where(part => part.ModuleName.Name == name)) block.WriteModule(package, file, part);
                }
            }
        });
        return block;
    }

    #region Types

    private TypeHome? HomeOf(NameRef declaredAt)
    {
        if (_homes.TryGetValue(declaredAt, out var home)) return home;

        foreach (var package in _context.Pkgs)
        {
            if (package.Files.FirstOrDefault(file => file.Filename != null && file.Filename == declaredAt.Span.File) is not { } file) continue;

            var declaration = NodeTree.Index(file.Hir).Values.OfType<Decl>().FirstOrDefault(candidate => NameOf(candidate) == declaredAt);
            if (declaration != null) return _homes[declaredAt] = new TypeHome(declaration, package, file, null, false);
        }

        return null;
    }

    private void CollectTypes(PackageContext package, PreparsedFile file)
    {
        var marksExports = !file.IsDeclarationFile || file.Hir.Body.OfType<ExportStmt>().Any();
        foreach (var statement in file.Hir.Body)
        {
            if (statement is DeclareModuleDecl module)
            {
                foreach (var member in module.Members) Add(member, module, !module.Hidden.Contains(member) && !ReturnedValue.IsIn(module, member));
            }
            else
            {
                Add((statement as ExportStmt)?.Declaration ?? statement as Decl, null, statement is ExportStmt || !marksExports);
            }
        }

        void Add(Decl? declaration, DeclareModuleDecl? module, bool isShared)
        {
            if (declaration != null && NameOf(declaration) is { } name) _homes[name] = new TypeHome(declaration, package, file, module, isShared);
        }
    }

    /// <summary>The name of the type <paramref name="declaration"/> declares, or <c>null</c> for one that declares no type.</summary>
    public static NameRef? NameOf(Decl declaration) => declaration switch
    {
        ClassDecl declared => declared.Name,
        InterfaceDecl declared => declared.Name,
        EnumDecl declared => declared.Name,
        _ => null,
    };

    /// <summary>The declaration of a type with a name of its own, or <c>null</c> for any other type.</summary>
    public static NameRef? DeclarationOf(Type type) => type switch
    {
        ClassType declared => declared.Definition.DeclaredAt,
        InterfaceType declared => declared.Definition.DeclaredAt,
        EnumType declared => declared.DeclaredAt,
        _ => null,
    };

    #endregion
}
