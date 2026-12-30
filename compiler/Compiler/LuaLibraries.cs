using System.Text.RegularExpressions;
using Nebra.Configuration;

namespace Nebra.Compiler;

/// <summary>
/// The names Lua's <c>require</c> answers with a library Lua brings along: it looks for a loaded
/// module of the name first, so a file of the same name is never read.
/// </summary>
internal static partial class LuaLibraries
{
    private static readonly HashSet<string> Everywhere = ["_G", "coroutine", "debug", "io", "math", "os", "package", "string", "table"];

    /// <summary>Whether <c>require(path)</c> gives a library of Lua in the interpreter <paramref name="target"/> stands for.</summary>
    public static bool Answers(string path, LuaVersion target)
    {
        return Everywhere.Contains(path) || target switch
        {
            LuaVersion.Lua52 => path == "bit32",
            LuaVersion.Lua53 => path is "bit32" or "utf8",
            LuaVersion.Lua54 => path == "utf8",
            LuaVersion.LuaJIT => path is "bit" or "ffi" or "jit",
            _ => false,
        };
    }

    /// <summary>Whether <paramref name="importStatement"/> gives the path of a module to Lua's own <c>require</c> as it is.</summary>
    public static bool AreAskedFirst(string importStatement) => RequireOfPath().IsMatch(importStatement);

    [GeneratedRegex(@"(?<![\w.:])(_G\.)?require\s*\(?\s*%s\s*(\)|$)")]
    private static partial Regex RequireOfPath();
}
