using Nebra.Compiler.Codegen;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Generates the Lua of every source file with a <see cref="ModuleEmitter"/>. An installed package
/// brings its own along.
/// </summary>
public sealed class CodegenPass() : Pass(PassName, PassScope.PerBuild, true)
{
    public const string PassName = "CodegenPass";

    public override bool Run(PassContext context)
    {
        var settings = PackageSettings.Of(context.Cache, context.Config);
        foreach (var pkg in context.Pkgs)
        {
            foreach (var file in pkg.Files.Where(file => !file.IsDeclarationFile && !settings.BringsItsLua(file.Filename)))
                new ModuleEmitter(context, pkg, file).Emit();
        }

        return true;
    }
}
