using KeraLua;
using Nebra.Compiler.Codegen;

namespace Nebra.Configuration;

/// <summary>
/// Checks the settings that hold Lua with places to fill in. They are written to the output as they
/// are, so a mistake in one of them would only show when a host loads that.
/// </summary>
internal static class LuaTemplates
{
    private const string Chunk = "=lua";

    /// <summary>What Lua says about <paramref name="template"/>, an <c>import_statement</c>, when it is no expression, or <c>null</c>.</summary>
    public static string? ProblemOfImport(string template)
    {
        if (template == new CodeSection().ImportStatement) return null;

        var expression = template.Replace("%s", "\"path\"");
        return ProblemOf($"return {expression}\n") ?? ProblemOf($"return ({expression}\n)");
    }

    /// <summary>What Lua says about <paramref name="template"/>, a <c>runtime_export</c>, when other statements cannot follow it, or <c>null</c>.</summary>
    public static string? ProblemOfExport(string template)
    {
        return ProblemOf(RuntimeGlobal.Fill(template, "Global", "value") + "\nreturn value");
    }

    private static string? ProblemOf(string code)
    {
        using var lua = new Lua(openLibs: false);
        if (lua.LoadString(code, Chunk) == LuaStatus.OK) return null;

        var message = lua.ToString(-1);
        return message[(message.IndexOf(": ", StringComparison.Ordinal) + 2)..];
    }
}
