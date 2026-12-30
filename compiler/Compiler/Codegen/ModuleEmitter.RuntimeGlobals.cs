using Nebra.IR;
using Nebra.PackageManager;

namespace Nebra.Compiler.Codegen;

/// <summary>
/// The default methods of a package with a <c>runtime_global</c>. A class of another project cannot
/// load the module that exports them, so it finds those of every module in the global.
/// </summary>
internal sealed partial class ModuleEmitter
{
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
        return $"({ReadGlobal(global, package.Name)}){(key == exported ? "." + key : $"[{LuaString.Quote(key)}]")}";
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

    /// <summary>The module at <paramref name="path"/> as an expression a member can be read from.</summary>
    private string Loaded(string path)
    {
        var loaded = _gen.ImportExpression(path, _gen.Global("require"));
        return IsCall(loaded) ? loaded : $"({loaded})";
    }

    private string ReadGlobal(string global, string packageName)
    {
        var message = $"the package '{packageName}' is not loaded: the global {global} is missing";
        return $"{RuntimeGlobal.Read(global)} or {_gen.Global("error")}({LuaString.Quote(message)}, 0)";
    }
}
