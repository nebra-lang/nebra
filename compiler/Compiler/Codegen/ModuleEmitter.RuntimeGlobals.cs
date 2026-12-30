using System.Text.RegularExpressions;
using Nebra.IR;
using Nebra.PackageManager;

namespace Nebra.Compiler.Codegen;

/// <summary>
/// The globals of the host an import goes through, also where the file has a variable of the same name,
/// and the default methods of a package with a <c>runtime_global</c>. A class of another project cannot
/// load the module that exports them, so it finds those of every module in the global.
/// </summary>
internal sealed partial class ModuleEmitter
{
    /// <summary>
    /// The global an import reads instead of loading a file, when it imports the root module of a
    /// package that declares a <c>runtime_global</c>. A missing global fails with the package's
    /// name rather than as an index of <c>nil</c> wherever an imported name is used.
    /// </summary>
    private string? RuntimeGlobalOf(ImportStmt import)
    {
        if (ResolvedImport(import) is not { RuntimeGlobal: { } global, IsPackageRoot: true } resolved) return null;

        return ReadGlobal(global, resolved.RuntimePackage ?? "", IsHiddenFrom(import, RuntimeGlobal.RootOf(global)));
    }

    /// <summary>The name <paramref name="import"/> reaches the global <paramref name="name"/> of its <c>import_statement</c> by.</summary>
    private string GlobalFor(ImportStmt import, string name) => IsHiddenFrom(import, name) ? _gen.Global(name) : name;

    /// <summary>The name code further down in the file reaches the global <paramref name="name"/> of the host by.</summary>
    private string HostGlobal(string name) => IsHidden(name) ? _gen.Global(name) : name;

    /// <summary>
    /// Whether <paramref name="import"/> may find something else by the name of the global <paramref name="name"/>.
    /// Before the imports a file starts with nothing can change the globals, and only another import can hide one.
    /// </summary>
    private bool IsHiddenFrom(ImportStmt import, string name)
    {
        var before = file.Hir.Body.TakeWhile(statement => statement is ImportStmt && statement != import).ToList();
        return before.Count < file.Hir.Body.Count && file.Hir.Body[before.Count] == import
            ? before.SelectMany(VariableUsage.NamesBoundBy).Any(bound => EmittedName(bound) == name)
            : IsHidden(name);
    }

    /// <summary>
    /// Whether the file has a variable called <paramref name="name"/> or gives code other globals. A global function
    /// of this name hides nothing, as it is the global from then on, only the <c>require</c> of Lua stays the one to use.
    /// </summary>
    private bool IsHidden(string name) =>
        _gen.HasOtherGlobals || (name == "require" ? _gen.IsDeclared(name) : DeclaredByName[name].Any(declared => !IsGlobalFunction(declared)));

    private bool IsGlobalFunction(NameRef name) => pkg.Syms.GetByID(name.Sym, out var symbol) && symbol.Flags.HasFlag(SymbolFlags.Global);

    /// <summary>
    /// What the root module of the package exports for the interfaces of its other modules. Each entry
    /// loads its module with the first call, so the order modules are loaded in stays the same.
    /// </summary>
    private IEnumerable<ExportName> DefaultsOfOtherModules()
    {
        foreach (var package in ctx.Pkgs)
        {
            foreach (var source in package.Files)
            {
                if (source.IsDeclarationFile || source.Filename == null || source.Filename == file.Filename || _names.OwnPathOf(source.Filename) == null) continue;
                if (DefaultExports(ctx, package, source) is not { Count: > 0 } defaults) continue;
                if (_names.Of(source.Filename) is not { } module || _names.PathOf(source.Filename, file.Filename!) is not { } path) continue;

                foreach (var export in defaults)
                {
                    var key = LuaString.Quote(KeyInGlobal(module, export.Name, ctx.Config.Name));
                    yield return new ExportName($"[{key}]", $"function(...) return {Loaded(path)}.{export.Name}(...) end");
                }
            }
        }
    }

    /// <summary>
    /// The expression reading the default method <paramref name="exported"/> of the module
    /// <paramref name="module"/> from the global of its package, or <c>null</c> when this file loads
    /// the module: <paramref name="declaringFile"/> belongs to no such package, or to the same as this one.
    /// </summary>
    private string? DefaultInGlobal(string declaringFile, string module, string exported)
    {
        var package = InstalledPackages.Of(ctx.Cache, ctx.Config).FirstOrDefault(package => package.Holds(declaringFile));
        if (package?.Manifest?.RuntimeGlobal is not { } global || string.IsNullOrWhiteSpace(global) || package.Holds(file.Filename!)) return null;

        var key = KeyInGlobal(module, exported, package.InstalledName, package.Name);
        var isHidden = IsHidden(RuntimeGlobal.RootOf(global));
        var read = ReadGlobal(global, package.Name, isHidden);
        return $"{(isHidden ? read : $"({read})")}{(key == exported ? "." + key : $"[{LuaString.Quote(key)}]")}";
    }

    /// <summary>
    /// The name the global holds a default method by: the one its module exports it by, for all but
    /// the root module behind the path of the module in the package.
    /// </summary>
    private static string KeyInGlobal(string module, string exported, params IEnumerable<string?> packageNames)
    {
        var path = module.EndsWith("/init", StringComparison.Ordinal) ? module[..^"/init".Length] : module;
        foreach (var name in packageNames.Where(name => !string.IsNullOrWhiteSpace(name)))
        {
            if (path == name) return exported;
            if (path.StartsWith(name + "/", StringComparison.Ordinal)) return $"{path[(name!.Length + 1)..]}.{exported}";
        }

        return path == "init" ? exported : $"{path}.{exported}";
    }

    /// <summary>
    /// The module at <paramref name="path"/> as an expression a member can be read from. An <c>import_statement</c> may
    /// end in a comment, which reaches up to the end of its line.
    /// </summary>
    private string Loaded(string path)
    {
        var loaded = _gen.ImportExpression(path, HostGlobal);
        if (IsCall(loaded)) return loaded;
        return loaded.Contains("--", StringComparison.Ordinal) ? $"({loaded}\n)" : $"({loaded})";
    }

    /// <summary>
    /// The expression reading the global <paramref name="global"/> of a package. Where a variable hides it, that is a call of
    /// a function at the top of the file, as the package may set its global only after the file has started.
    /// </summary>
    private string ReadGlobal(string global, string packageName, bool isHidden)
    {
        var message = LuaString.Quote($"the package '{packageName}' is not loaded: the global {global} is missing");
        if (!isHidden) return $"{RuntimeGlobal.Read(global)} or {_gen.Global("error")}({message}, 0)";

        return _gen.RequireHelper("package_" + NoLetter().Replace(global, "_"), name =>
            $"local function {name}() return {RuntimeGlobal.Read(global)} or error({message}, 0) end") + "()";
    }

    [GeneratedRegex("[^A-Za-z0-9_]")]
    private static partial Regex NoLetter();
}
