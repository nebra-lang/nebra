using Nebra.Compiler.Annotations;
using Nebra.Compiler.Passes;
using Nebra.Configuration;
using Nebra.IR;
using Nebra.PackageManager;

namespace Nebra.Compiler;

/// <summary>
/// A declaration the reflection registry can describe: the id it is registered under, what kind
/// of declaration it is, and whether the configured mode records it.
/// </summary>
public sealed record ReflectionEntry(string Id, string Kind, string Name, Decl Declaration, string? File, bool Recorded);

/// <summary>
/// The declarations a build describes to runtime reflection, with the ids <c>reflect.get</c>
/// finds them under. Collected the way the code generator registers them: top-level functions and
/// variables of the project's own files, overloads once, and all classes, interfaces and enums. What a
/// dependency registers is up to its own build, so of those only the modules are known.
/// </summary>
/// <param name="entries">The declarations at the top level of the files.</param>
/// <param name="dependencyModules">The namespaces dependencies register theirs under.</param>
/// <param name="blockEntries">The classes, interfaces and enums of blocks and functions.</param>
/// <param name="isUsed">Whether any code of the build uses the <c>reflect</c> library.</param>
public sealed class ReflectionRegistry(IReadOnlyList<ReflectionEntry> entries, IReadOnlySet<string>? dependencyModules = null,
    IReadOnlyList<ReflectionEntry>? blockEntries = null, bool isUsed = false)
{
    public const string CacheKey = "Reflection";

    private readonly Dictionary<string, ReflectionEntry> _blockEntries = (blockEntries ?? []).ToDictionary(entry => entry.Id, StringComparer.Ordinal);

    /// <summary>
    /// The declarations with an id that code can be written with. That of a type in a block or function
    /// changes with its place in the file, so it is only found by <see cref="Find"/>.
    /// </summary>
    public IReadOnlyList<ReflectionEntry> Entries { get; } = entries;

    /// <summary>
    /// Whether the types of blocks and functions are recorded without being marked. Each run of the block
    /// records them anew, which a program that never asks for them is spared. In the REPL the next
    /// input may ask.
    /// </summary>
    public bool IsUsed { get; } = isUsed;

    public ReflectionEntry? Find(string id)
    {
        return Entries.FirstOrDefault(entry => entry.Id == id) ?? _blockEntries.GetValueOrDefault(id);
    }

    /// <summary>The entry of a type that a block or function declares, or <c>null</c> for one declared elsewhere.</summary>
    public ReflectionEntry? FindInBlock(string id) => _blockEntries.GetValueOrDefault(id);

    /// <summary>Whether <paramref name="id"/> names something in a module of a dependency.</summary>
    public bool IsOfDependency(string id)
    {
        var separator = id.IndexOf("::", StringComparison.Ordinal);
        return separator > 0 && dependencyModules != null && dependencyModules.Contains(id[..separator]);
    }

    public static ReflectionRegistry Collect(PassContext context)
    {
        var entries = new List<ReflectionEntry>();
        var blockEntries = new List<ReflectionEntry>();
        var config = context.Config;
        var isUsed = config.ReplMode;

        foreach (var (package, file) in context.Pkgs.SelectMany(package => package.Files.Where(file => !file.IsDeclarationFile).Select(file => (package, file))).DistinctBy(source => source.file))
        {
            var nodes = NodeTree.Index(file.Hir).Values;
            isUsed = isUsed || ReflectLibrary.IsUsedBy(nodes, package);
            var prefix = Namespace(context, file.Filename);
            blockEntries.AddRange(EntriesOfBlocks(file, nodes, prefix, config));
            if (package.IsLibrary) continue;

            foreach (var statement in file.Hir.Body)
            {
                var declaration = statement is ExportStmt export ? export.Declaration : statement as Decl;
                entries.AddRange(EntriesOf(declaration, prefix, file.Filename, config));
            }
        }

        return new ReflectionRegistry(entries.DistinctBy(entry => entry.Id).ToList(), DependencyModules(context), blockEntries.DistinctBy(entry => entry.Id).ToList(), isUsed);
    }

    private static IEnumerable<ReflectionEntry> EntriesOfBlocks(PreparsedFile file, IEnumerable<Node> nodes, string prefix, Config config)
    {
        var types = nodes.OfType<Decl>().Where(declaration => declaration is ClassDecl or InterfaceDecl or EnumDecl).ToList();
        if (types.Count == 0) return [];

        var top = file.Hir.Body.Select(statement => statement is ExportStmt export ? export.Declaration : statement as Decl).OfType<Decl>().ToHashSet<Decl>(ReferenceEqualityComparer.Instance);
        return types.Where(declaration => !top.Contains(declaration)).SelectMany(declaration => EntriesOf(declaration, prefix, file.Filename, config))
            .Select(entry => entry with { Id = IdInBlock(entry.Id, NameOf(entry.Declaration)) });
    }

    private static NameRef NameOf(Decl declaration) => declaration switch
    {
        ClassDecl declared => declared.Name,
        InterfaceDecl declared => declared.Name,
        EnumDecl declared => declared.Name,
        _ => throw new InvalidOperationException($"{declaration.GetType().Name} is no type"),
    };

    /// <summary>
    /// The id of a type that a block or function declares, made of the one it would have at the top level
    /// and its place: a file may declare any number of them under one name.
    /// </summary>
    public static string IdInBlock(string id, NameRef name) => $"{id}@{name.Span.StartLn}:{name.Span.StartCol}";

    /// <summary>
    /// The namespaces other projects register their declarations under, whether they come as sources or
    /// as generated declarations, and whether those are installed or found through <c>globals</c>.
    /// </summary>
    private static HashSet<string> DependencyModules(PassContext context)
    {
        var modules = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in context.Pkgs.Where(package => package.IsLibrary).SelectMany(package => package.Files))
        {
            if (!file.IsDeclarationFile)
            {
                modules.Add(Namespace(context, file.Filename));
                continue;
            }

            if (file.Filename == null || file.Filename.StartsWith(ResolveLibsPass.EmbeddedRoot, StringComparison.Ordinal)) continue;

            var declared = file.Hir.Body.OfType<DeclareModuleDecl>().ToList();
            modules.UnionWith(declared.SelectMany(module => module.Members).Concat(file.Hir.Body).OfType<IAnnotated>().Select(member => BuiltinAnnotations.ExtractCompiled(member.Annotations)).OfType<string>());
            foreach (var module in declared.Select(module => PathInPackage(module.ModuleName.Name)))
            {
                modules.Add(module.Length == 0 ? "init" : module);
                if (module.Length > 0) modules.Add(module + "/init");
            }
        }

        return modules;
    }

    /// <summary>The path of <paramref name="module"/> without the name of its package, which takes two segments when it has a scope.</summary>
    private static string PathInPackage(string module)
    {
        return string.Join('/', module.Split('/').Skip(module.StartsWith('@') ? 2 : 1));
    }

    /// <summary>
    /// The namespace the declarations of <paramref name="file"/> are registered under: its module
    /// path, the path from the source directory of the package it belongs to (<c>Client/Index</c>).
    /// A dependency's file is named from the dependency's own source directory, which is the name
    /// its own build registers it under and the module name its generated declarations carry.
    /// Being derived from the file alone, it is the same in every build, whatever order the files
    /// are read in.
    /// </summary>
    /// <param name="isLibrary">Whether the file is one of the shared declaration libraries, which use the project name.</param>
    public static string Namespace(PassContext context, string? file, bool isLibrary = false)
    {
        if (isLibrary || string.IsNullOrEmpty(file) || !Path.IsPathRooted(file)) return context.Config.Name ?? Fallback;

        file = Path.GetFullPath(file);
        var config = context.Config;

        var own = ModulePath(file, Path.Combine(config.ProjectRoot, config.Source));
        if (own != null) return own;

        foreach (var dependency in InstalledPackages.Of(context.Cache, context.Config))
        {
            var source = Path.Combine(dependency.RootPath, dependency.Manifest?.Source ?? "");
            var path = ModulePath(file, source) ?? ModulePath(file, dependency.RootPath);
            if (path != null) return path;
        }

        var name = Path.GetFileNameWithoutExtension(file);
        return string.IsNullOrEmpty(name) ? Fallback : name;
    }

    private const string Fallback = "main";

    /// <summary>
    /// The path of <paramref name="file"/> from <paramref name="directory"/>, without its extension; null when it lies outside
    /// or in a package installed there.
    /// </summary>
    private static string? ModulePath(string file, string directory)
    {
        if (!SourcePaths.IsInside(file, directory)) return null;

        var path = Path.ChangeExtension(Path.GetRelativePath(Path.GetFullPath(directory), file), null).Replace('\\', '/');
        return SourcePaths.IsInstalled(path) ? null : path;
    }

    /// <summary>Whether the configured mode records a declaration carrying <paramref name="annotations"/>.</summary>
    public static bool IsRecorded(Config config, IEnumerable<Annotation> annotations)
    {
        return config.Reflection.Mode switch
        {
            ReflectionMode.All => true,
            ReflectionMode.Annotated => IsMarked(annotations),
            _ => false
        };
    }

    /// <summary>Whether <c>@reflectable</c> is among <paramref name="annotations"/>.</summary>
    public static bool IsMarked(IEnumerable<Annotation> annotations) => annotations.Any(annotation => annotation.Name.Name == BuiltinAnnotations.Reflectable);

    private static IEnumerable<ReflectionEntry> EntriesOf(Decl? declaration, string prefix, string? file, Config config)
    {
        switch (declaration)
        {
            case ClassDecl { IsDeclare: false } classDecl:
                yield return Entry(prefix, "class", classDecl.Name.Name, classDecl, file, classDecl.Annotations, config);
                break;
            case InterfaceDecl { IsDeclare: false } interfaceDecl:
                yield return Entry(prefix, "interface", interfaceDecl.Name.Name, interfaceDecl, file, interfaceDecl.Annotations, config);
                break;
            case EnumDecl { IsDeclare: false } enumDecl:
                yield return Entry(prefix, "enum", enumDecl.Name.Name, enumDecl, file, enumDecl.Annotations, config);
                break;
            case FunctionDecl { NamePath.Count: 1, MethodName: null } function:
                yield return Entry(prefix, "function", function.NamePath[0].Name, function, file, function.Annotations, config);
                break;
            case LocalFunctionDecl function:
                yield return Entry(prefix, "function", function.Name.Name, function, file, function.Annotations, config);
                break;
            case LocalDecl local:
                foreach (var variable in local.Variables)
                {
                    yield return Entry(prefix, "variable", variable.Name.Name, local, file, local.Annotations, config);
                }
                break;
        }
    }

    private static ReflectionEntry Entry(string prefix, string kind, string name, Decl declaration, string? file, List<Annotation> annotations, Config config)
    {
        return new ReflectionEntry($"{prefix}::{name}", kind, name, declaration, file, IsRecorded(config, annotations));
    }
}
