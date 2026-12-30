using System.Text;
using KeraLua;

namespace Nebra.Runtime;

/// <summary>
/// The standard input for everything that reads lines of it besides the scripts themselves. Lua reads ahead into a
/// buffer .NET knows nothing of, so input that is piped in is read through Lua here as well, and each line is read once,
/// by <c>io.read</c>, by <c>console.input</c> or by the REPL.
/// </summary>
public static class StandardInput
{
    private const string ReadLineSource = """
        local input = io.stdin
        return function() return (input:read("L")) end
        """;

    private static readonly Lazy<Lua> Reader = new(CreateReader);

    /// <summary>Reads the next line without its line end, or returns <c>null</c> when the input has ended.</summary>
    public static string? ReadLine() => Console.IsInputRedirected ? ReadPipedLine() : Console.ReadLine();

    private static string? ReadPipedLine()
    {
        lock (Reader)
        {
            var state = Reader.Value;
            state.PushCopy(-1);
            var line = state.PCall(0, 1, 0) == LuaStatus.OK && state.IsString(-1) ? state.ToString(-1, false) : null;
            state.Pop(1);
            return line == null ? null : WithoutLineEnd(line);
        }
    }

    private static string WithoutLineEnd(string line)
    {
        if (!line.EndsWith('\n')) return line;
        return line.EndsWith("\r\n", StringComparison.Ordinal) ? line[..^2] : line[..^1];
    }

    private static Lua CreateReader()
    {
        var state = new Lua { Encoding = Encoding.UTF8 };
        state.OpenLibs();
        if (state.LoadString(ReadLineSource, "=[nebra]") != LuaStatus.OK || state.PCall(0, 1, 0) != LuaStatus.OK)
            throw new InvalidOperationException(state.ToString(-1, false));
        return state;
    }
}
