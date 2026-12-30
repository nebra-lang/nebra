namespace Nebra.Compiler.Passes;

/// <summary>Adds the imports of <c>auto_imports</c> to the files of the project. Those of installed packages follow their own settings.</summary>
public sealed class AddAutomaticImportsPass() : Pass(PassName, PassScope.PerBuild)
{
    public const string PassName = "AddAutomaticImports";

    public override bool Run(PassContext context)
    {
        if (context.Config.Code.AutoImports.Count == 0) return true;

        var imports = AutomaticImports.Of(context);
        foreach (var file in context.Pkgs.Where(package => !package.IsLibrary).SelectMany(package => package.Files)) imports.AddTo(file, context.NodeAlloc);
        return true;
    }
}
