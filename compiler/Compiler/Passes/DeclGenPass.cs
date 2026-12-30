using Nebra.Compiler.Declarations;
using Nebra.Configuration;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Writes the declarations of everything a project exports, which other projects use in place of
/// its sources, and stores them for the build to write beside the compiled Lua.
/// </summary>
public sealed class DeclGenPass() : Pass(PassName, PassScope.PerBuild, true)
{
    public const string PassName = "DeclGen";

    /// <summary>
    /// The name of the file the declarations of a project are written to: that of the project
    /// without its scope, or <c>index.d.neb</c> without a name.
    /// </summary>
    public static string FileNameOf(Config config) =>
        (string.IsNullOrWhiteSpace(config.Name) ? "index" : config.Name[(config.Name.LastIndexOf('/') + 1)..]) + ".d.neb";

    public override bool Run(PassContext context)
    {
        if (context.Config.GenerateDeclarations && new DeclarationGenerator(context).Generate() is { } declarations)
            context.Cache["GeneratedDeclarations"] = declarations;

        return true;
    }
}
