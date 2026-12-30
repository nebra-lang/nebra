using Nebra.Compiler.Codegen;

namespace Nebra.Compiler.Passes;

/// <summary>Generates the Lua of every source file with a <see cref="ModuleEmitter"/>.</summary>
public sealed class CodegenPass() : Pass(PassName, PassScope.PerBuild, true)
{
    public const string PassName = "CodegenPass";

    public override bool Run(PassContext context)
    {
        foreach (var pkg in context.Pkgs)
        {
            foreach (var file in pkg.Files.Where(file => !file.IsDeclarationFile))
                new ModuleEmitter(context, pkg, file).Emit();
        }

        return true;
    }
}
