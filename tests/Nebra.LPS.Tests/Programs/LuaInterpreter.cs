using System.Diagnostics;
using System.Text;
using KeraLua;
using Nebra.Configuration;

namespace Nebra.LPS.Tests.Programs;

/// <summary>
/// Runs generated Lua. Lua 5.4 is part of the runtime and always there. The other versions run in
/// the interpreter found on the path, or at the place a variable such as <c>NEBRA_TEST_LUA51</c> or
/// <c>NEBRA_TEST_LUAJIT</c> names.
/// </summary>
internal static class LuaInterpreter
{
    private const string Capture = """
        local lines = {}
        print = function(...)
            local values = { ... }
            for index = 1, select("#", ...) do values[index] = tostring(values[index]) end
            lines[#lines + 1] = table.concat(values, "\t", 1, select("#", ...)) .. "\n"
        end
        local ok, message = xpcall(function() dofile(...) end, function(message) return tostring(message) end)
        if not ok then lines[#lines + 1] = "error: " .. message .. "\n" end
        return table.concat(lines)
        """;

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    /// <summary>
    /// What <c>main.lua</c> in <paramref name="directory"/> prints, or <c>null</c> when there is no
    /// interpreter of <paramref name="version"/> on this machine.
    /// </summary>
    public static string? Run(LuaVersion version, string directory)
    {
        if (version == LuaVersion.Lua54) return RunEmbedded(directory);
        return Find(version) is { } binary ? RunProcess(binary, directory) : null;
    }

    private static string RunEmbedded(string directory)
    {
        using var lua = new Lua { Encoding = Encoding.UTF8 };
        lua.GetGlobal("package");
        lua.PushString(Path.Combine(directory, "?.lua"));
        lua.SetField(-2, "path");
        lua.Pop(1);
        lua.LoadString("local main = ...\n" + Capture.Replace("dofile(...)", "dofile(main)"));
        lua.PushString(Path.Combine(directory, "main.lua"));
        lua.Call(1, 1);
        return lua.ToString(-1)!;
    }

    private static string RunProcess(string binary, string directory)
    {
        var start = new ProcessStartInfo(binary)
        {
            WorkingDirectory = directory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("-e");
        start.ArgumentList.Add("package.path = './?.lua'");
        start.ArgumentList.Add("main.lua");
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(Limit))
        {
            process.Kill();
            return "error: the program does not end\n";
        }

        var message = errors.Result.Split('\n')[0];
        return output.Result + (process.ExitCode == 0 ? "" : $"error: {message[(message.IndexOf(": ", StringComparison.Ordinal) + 2)..]}\n");
    }

    private static string? Find(LuaVersion version)
    {
        var (variable, name) = version switch
        {
            LuaVersion.Lua51 => ("NEBRA_TEST_LUA51", "lua5.1"),
            LuaVersion.Lua52 => ("NEBRA_TEST_LUA52", "lua5.2"),
            LuaVersion.Lua53 => ("NEBRA_TEST_LUA53", "lua5.3"),
            LuaVersion.LuaJIT => ("NEBRA_TEST_LUAJIT", "luajit"),
            _ => throw new ArgumentOutOfRangeException(nameof(version), version, null),
        };
        if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } configured) return configured;

        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(directory => Path.Combine(directory, OperatingSystem.IsWindows() ? name + ".exe" : name))
            .FirstOrDefault(File.Exists);
    }
}
