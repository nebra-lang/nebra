using System.Reflection;
using Nebra.Diagnostics;
using Nebra.IR;
using Nebra.PackageManager;
using Nebra.Syntax;

namespace Nebra.Compiler.Passes;

public sealed class ResolveLibsPass() : Pass(PassName, PassScope.PerBuild)
{
    public const string PassName = "ResolveLibs";

    /// <summary>
    /// Logical filename used by the embedded stdlib so disable lookups can
    /// distinguish <c>std.d.neb</c> entries (subject to user toggles) from
    /// runtime-only declaration files such as <c>http.d.neb</c>.
    /// </summary>
    private const string StdLogicalName = "std.d.neb";

    internal const string EmbeddedRoot = "<stdlib>/";

    /// <summary>The environment of annotation files, loaded only while one is compiled.</summary>
    private const string AnnotationLogicalName = "annotation.d.neb";

    public override bool Run(PassContext context)
    {
        LoadDeclarationFiles(context);
        DropReplacedVariables(context);
        return context.IsAnalysis || context.Pkgs.All(package => package.Files.All(file => !file.IsDeclarationFile || !file.HasSyntaxErrors));
    }

    /// <summary>
    /// Loads what the project's code finds at runtime. An annotation file runs inside of the
    /// compiler, where nothing but the standard library and its own environment exists.
    /// </summary>
    private void LoadDeclarationFiles(PassContext context)
    {
        LoadEmbeddedStdlibDeclarations(context, StdlibFilesInSource(context));
        if (context.Config.AnnotationFile) return;

        var baseDir = context.Config.ProjectRoot;

        foreach (var globPath in context.Config.Globals)
        {
            var fullPath = Path.IsPathRooted(globPath)
                ? globPath
                : Path.Combine(baseDir, globPath);

            if (Directory.Exists(fullPath))
            {
                foreach (var file in Directory.GetFiles(fullPath, "*.d.neb", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                    LoadGlobalFile(context, file);
            }
            else if (context.Config.SourceExists(fullPath) && fullPath.EndsWith(".d.neb", StringComparison.OrdinalIgnoreCase))
            {
                LoadGlobalFile(context, fullPath);
            }
            else
            {
                context.Diag.Report(TextSpan.Empty, DiagnosticCode.WrnGlobalsWithoutEffect, globPath,
                    File.Exists(fullPath) ? "is no '.d.neb' file" : "does not exist");
            }
        }

        foreach (var file in SourceDeclarationFiles(context))
            LoadDeclFile(context, file);

        foreach (var pkg in GetInstalledPackages(context))
        {
            if (!Directory.Exists(pkg.RootPath)) continue;

            foreach (var file in InstalledPackages.EnumerateFilesSafely(pkg.RootPath, "*.d.neb"))
            {
                if (pkg.RepeatsItsSources(file) || BelongsToNestedProject(file, pkg.RootPath)) continue;
                LoadDeclFile(context, file);
            }
        }
    }

    /// <summary>
    /// The declaration files in the project's source directory that declare globals. One that
    /// exports something is a module, read only where it is imported.
    /// </summary>
    private static IEnumerable<string> SourceDeclarationFiles(PassContext context)
    {
        if (context.Config.AnnotationFile || string.IsNullOrEmpty(context.Config.ProjectRoot)) return [];

        var sourceRoot = Path.GetFullPath(Path.Combine(context.Config.ProjectRoot, context.Config.Source));
        if (!Directory.Exists(sourceRoot)) return [];

        var outputRoot = Path.GetFullPath(Path.Combine(context.Config.ProjectRoot, context.Config.Output));
        var globals = context.Config.Globals
            .Select(entry => Path.GetFullPath(Path.IsPathRooted(entry) ? entry : Path.Combine(context.Config.ProjectRoot, entry)))
            .ToList();

        return InstalledPackages.EnumerateFilesSafely(sourceRoot, "*.d.neb")
            .Where(file => !IsUnder(file, outputRoot) && !globals.Any(global => file == global || IsUnder(file, global)))
            .Where(file => !BelongsToNestedProject(file, sourceRoot) && !ExportsDeclarations(context, file));
    }

    /// <summary>
    /// Whether a file below <paramref name="root"/> belongs to another project: one nested there
    /// with a configuration of its own, such as a package's test project, or an installed package.
    /// </summary>
    private static bool BelongsToNestedProject(string file, string root)
    {
        for (var directory = Path.GetDirectoryName(file); directory != null && IsUnder(directory, root); directory = Path.GetDirectoryName(directory))
        {
            if (File.Exists(Path.Combine(directory, "nebra.toml")) || Path.GetFileName(directory) == "nebra_modules") return true;
        }

        return false;
    }

    private static bool ExportsDeclarations(PassContext context, string file)
    {
        try
        {
            return ParseTreeCache.Parse(context.Config.ReadSource(file)).block()?.stmt().Any(statement => statement is NebraParser.ExportStat_Context) == true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// Reports whether <paramref name="path"/> sits inside <paramref name="root"/>. Used to leave
    /// a dependency's own build output out of the declaration scan: the declarations it generates
    /// there restate what its sources already declare, and loading both makes every exported
    /// symbol collide with itself.
    /// </summary>
    private static bool IsUnder(string path, string? root)
    {
        if (string.IsNullOrEmpty(root)) return false;

        var full = Path.GetFullPath(path);
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Loads the runtime's built-in .d.neb declarations that are embedded in the
    /// compiler assembly (see Nebra.csproj). Each resource is materialised with a
    /// pseudo path like "&lt;stdlib&gt;/http.d.neb" so diagnostics remain readable.
    /// The base Lua type definitions in <c>std.d.neb</c> can be partially or
    /// fully suppressed via the <c>[stdlib]</c> section of <c>nebra.toml</c>, and the libraries of
    /// the embedded runtime, such as <c>json</c>, by name.
    /// </summary>
    private static void LoadEmbeddedStdlibDeclarations(PassContext context, HashSet<string> inSource)
    {
        var stdlib = context.Config.Stdlib;
        var asm = typeof(ResolveLibsPass).Assembly;
        foreach (var name in asm.GetManifestResourceNames())
        {
            if (!name.EndsWith(".d.neb", StringComparison.OrdinalIgnoreCase)) continue;

            var logicalName = ExtractLogicalName(name);
            if (inSource.Contains(logicalName)) continue;
            var isStd = string.Equals(logicalName, StdLogicalName, StringComparison.OrdinalIgnoreCase);
            if (isStd && !stdlib.Enabled) continue;

            var isAnnotationEnvironment = string.Equals(logicalName, AnnotationLogicalName, StringComparison.OrdinalIgnoreCase);
            if (isAnnotationEnvironment && !context.Config.AnnotationFile) continue;

            string? source;
            try
            {
                using var stream = asm.GetManifestResourceStream(name);
                if (stream == null) continue;
                using var reader = new StreamReader(stream);
                source = reader.ReadToEnd();
            }
            catch
            {
                continue;
            }

            var library = logicalName[..^".d.neb".Length];
            var disabled = stdlib.Disabled.Where(entry => isStd || entry.Split('.')[0] == library).ToHashSet(StringComparer.Ordinal);
            LoadDeclSource(context, EmbeddedRoot + logicalName, source, disabled);
        }
    }

    /// <summary>
    /// Drops the variables of the standard library that another declaration file declares as well,
    /// such as the <c>utf8</c> of a platform whose Lua version has none.
    /// </summary>
    private static void DropReplacedVariables(PassContext context)
    {
        var files = context.Pkgs.SelectMany(package => package.Files).Where(file => file.IsDeclarationFile).ToLookup(IsEmbedded);
        var replaced = files[false].Where(file => !file.Hir.Body.Any(statement => statement is ExportStmt))
            .SelectMany(file => file.Hir.Body.OfType<DeclareVariableDecl>())
            .Select(variable => variable.Name.Name)
            .ToHashSet(StringComparer.Ordinal);
        if (replaced.Count == 0) return;

        foreach (var file in files[true])
            file.Hir.Body.RemoveAll(statement => statement is DeclareVariableDecl variable && replaced.Contains(variable.Name.Name));
    }

    private static bool IsEmbedded(PreparsedFile file) => file.Filename?.StartsWith(EmbeddedRoot, StringComparison.Ordinal) == true;

    /// <summary>
    /// The files of the standard library the project's sources hold themselves, under a directory
    /// named <c>stdlib</c>, as the compiler's own repository does. They take the place of the
    /// embedded copies, so editing one is checked against itself instead of declaring its names twice.
    /// </summary>
    private static HashSet<string> StdlibFilesInSource(PassContext context)
    {
        return SourceDeclarationFiles(context)
            .Where(file => string.Equals(Path.GetFileName(Path.GetDirectoryName(file)), "stdlib", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string ExtractLogicalName(string resourceName)
    {
        var lastDot = resourceName.LastIndexOf(".d.neb", StringComparison.OrdinalIgnoreCase);
        if (lastDot < 0) return resourceName;
        var prefix = resourceName[..lastDot];
        var slash = prefix.LastIndexOf('.');
        var baseName = slash >= 0 ? prefix[(slash + 1)..] : prefix;
        return baseName + ".d.neb";
    }

    private static IReadOnlyList<InstalledPackage> GetInstalledPackages(PassContext context)
    {
        if (context.Cache.TryGetValue(InstalledPackages.CacheKey, out var cached)
            && cached is IReadOnlyList<InstalledPackage> list)
            return list;
        return InstalledPackages.Discover(context.Config.ProjectRoot);
    }

    /// <summary>Warns once about each disabled name that neither the Lua library nor one of the other embedded libraries has.</summary>
    private static void ReportUnknownStdlibNames(PassContext context, IRScript script, HashSet<string> disabled)
    {
        var libraries = typeof(ResolveLibsPass).Assembly.GetManifestResourceNames()
            .Where(resource => resource.EndsWith(".d.neb", StringComparison.OrdinalIgnoreCase))
            .Select(resource => ExtractLogicalName(resource)[..^".d.neb".Length])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var name in disabled.Where(name => !libraries.Contains(name.Split('.')[0]) && !StdlibNames.IsDeclared(script, name)))
        {
            if (context.Cache.TryAdd($"unknown_stdlib_name:{name}", true))
                context.Diag.Report(TextSpan.Empty, DiagnosticCode.WrnUnknownStdlibName, name);
        }
    }

    /// <summary>Loads a file named by <c>globals</c>, with a warning when it cannot be read.</summary>
    private static void LoadGlobalFile(PassContext context, string filePath)
    {
        if (LoadDeclFile(context, filePath)) return;

        var name = Path.GetRelativePath(context.Config.ProjectRoot, filePath).Replace('\\', '/');
        context.Diag.Report(TextSpan.Empty, DiagnosticCode.WrnGlobalsWithoutEffect, name, "cannot be read");
    }

    private static bool LoadDeclFile(PassContext context, string filePath)
    {
        string source;
        try
        {
            source = context.Config.ReadSource(filePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        LoadDeclSource(context, filePath, source, disabled: null);
        return true;
    }

    /// <summary>
    /// Lowers a declaration source into the build's library package, once; every other package
    /// sees its declarations through that package. A file some package compiles as its own
    /// source cannot be shared that way without that package seeing it twice, so it is lowered
    /// into each of the other packages instead, each getting its own IR because later passes
    /// mutate it in place.
    /// </summary>
    private static void LoadDeclSource(PassContext context, string filePath, string source, HashSet<string>? disabled)
    {
        var library = context.Pkgs.FirstOrDefault(p => p.IsLibrary);
        var ownedAsSource = context.Pkgs.Any(p => !p.IsLibrary && p.Files.Any(f => f.Filename == filePath));

        var targets = library != null && !ownedAsSource
            ? [library]
            : context.Pkgs.Where(p => !p.IsLibrary && p.Files.All(f => f.Filename != filePath)).ToList();

        foreach (var pkg in targets.Where(p => p.Files.All(f => f.Filename != filePath)))
        {
            if (SourceLoader.Load(filePath, source, context.NodeAlloc, context.Diag, context.Config) is not { } file) continue;

            if (disabled is { Count: > 0 })
            {
                ReportUnknownStdlibNames(context, file.Hir, disabled);
                ApplyStdlibDisable(file.Hir, disabled);
            }

            pkg.Files.Add(file);
        }
    }

    /// <summary>
    /// Drops top-level declarations and package members named in
    /// <see cref="StdlibSection.Disabled"/>. Bare names match a top-level
    /// function, variable, module, interface, class or enum; a dotted name
    /// (<c>"pkg.member"</c>) drills into the package's underlying interface,
    /// class, module or struct type and removes the named member.
    /// </summary>
    private static void ApplyStdlibDisable(IRScript script, HashSet<string> disabled)
    {
        var typeByName = new Dictionary<string, Decl>(StringComparer.Ordinal);
        foreach (var stmt in script.Body)
        {
            switch (stmt)
            {
                case InterfaceDecl idecl: typeByName[idecl.Name.Name] = idecl; break;
                case ClassDecl cdecl: typeByName[cdecl.Name.Name] = cdecl; break;
            }
        }

        Decl? ResolvePackage(string name)
        {
            foreach (var stmt in script.Body)
            {
                switch (stmt)
                {
                    case DeclareVariableDecl dv when dv.Name.Name == name:
                        if (dv.TypeAnnotation is NamedTypeRef nt && typeByName.TryGetValue(nt.Name.Name, out var t))
                            return t;
                        return dv;
                    case DeclareModuleDecl mdecl when mdecl.ModuleName.Name == name:
                        return mdecl;
                }
            }
            return null;
        }

        foreach (var name in disabled)
        {
            var dot = name.IndexOf('.');
            if (dot < 0) continue;
            var pkg = name[..dot];
            var member = name[(dot + 1)..];
            var target = ResolvePackage(pkg);
            switch (target)
            {
                case InterfaceDecl idecl:
                    idecl.Methods.RemoveAll(m => m.Name.Name == member);
                    idecl.Fields.RemoveAll(f => f.Name.Name == member);
                    break;
                case ClassDecl cdecl:
                    cdecl.Methods.RemoveAll(m => m.Name.Name == member);
                    cdecl.Fields.RemoveAll(f => f.Name.Name == member);
                    cdecl.Accessors.RemoveAll(a => a.Name.Name == member);
                    break;
                case DeclareModuleDecl mdecl:
                    mdecl.Members.RemoveAll(d => d switch
                    {
                        DeclareFunctionDecl df => df.NamePath.Count == 1 && df.NamePath[0].Name == member,
                        DeclareVariableDecl dv => dv.Name.Name == member,
                        _ => false
                    });
                    break;
                case DeclareVariableDecl dv when dv.TypeAnnotation is StructTypeRef str:
                    str.Fields.RemoveAll(f => f.Name.Name == member);
                    break;
            }
        }

        var bare = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in disabled)
            if (name.IndexOf('.') < 0)
                bare.Add(name);

        if (bare.Count == 0) return;

        script.Body.RemoveAll(stmt => stmt switch
        {
            DeclareFunctionDecl df => df.NamePath.Count == 1 && bare.Contains(df.NamePath[0].Name),
            DeclareVariableDecl dv => bare.Contains(dv.Name.Name),
            DeclareModuleDecl mdecl => bare.Contains(mdecl.ModuleName.Name),
            InterfaceDecl idecl => bare.Contains(idecl.Name.Name),
            ClassDecl cdecl => bare.Contains(cdecl.Name.Name),
            EnumDecl edecl => bare.Contains(edecl.Name.Name),
            _ => false
        });
    }
}
