using System.Reflection;
using KeraLua;

namespace Nebra.Runtime.Library;

/// <summary>
/// The functions an older version of Lua has and the embedded one lacks, such as <c>unpack</c> and, for
/// LuaJIT, the library <c>bit</c> its bitwise operators are compiled to. What changes how Lua itself works,
/// such as <c>setfenv</c>, <c>module</c> and <c>ffi</c>, is not among them.
/// </summary>
internal static class OlderGlobals
{
    private const string ResourceName = "older_globals.lua";

    private static readonly HashSet<string> Versions = ["5.1", "5.2", "jit"];

    private static readonly LuaFunction[] Functions =
    [
        state => Push(state, lua => lua.PushNumber(Math.Sinh(lua.ToNumber(1)))),
        state => Push(state, lua => lua.PushNumber(Math.Cosh(lua.ToNumber(1)))),
        state => Push(state, lua => lua.PushNumber(Math.Tanh(lua.ToNumber(1)))),
        state => Push(state, lua => lua.PushNumber(Math.ScaleB(lua.ToNumber(1), (int)lua.ToNumber(2)))),
        state => Push(state, lua => lua.PushInteger(Math.ILogB(lua.ToNumber(1)))),
    ];

    /// <summary>Adds the functions of the Lua <paramref name="version"/>, such as <c>5.1</c> or <c>jit</c>, to <paramref name="state"/>.</summary>
    public static void Install(Lua state, string version)
    {
        if (!Versions.Contains(version)) return;

        if (state.LoadString(Source(), "=[nebra]") != LuaStatus.OK) throw new InvalidOperationException(state.ToString(-1, false));

        state.PushString(version);
        foreach (var function in Functions) state.PushCFunction(function);
        if (state.PCall(Functions.Length + 1, 0, 0) != LuaStatus.OK) throw new InvalidOperationException(state.ToString(-1, false));
    }

    private static int Push(nint state, Action<Lua> push)
    {
        push(Lua.FromIntPtr(state));
        return 1;
    }

    private static string Source()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var name = assembly.GetManifestResourceNames().Single(name => name.EndsWith("." + ResourceName, StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }
}
