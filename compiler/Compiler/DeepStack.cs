using System.Runtime.ExceptionServices;

namespace Nebra.Compiler;

/// <summary>
/// Runs work on a thread whose stack is large enough for deeply nested programs. The parser and
/// every pass follow the nesting of a program by recursion, and a threadpool thread, on which the
/// language server compiles, ends the process after a few hundred levels.
/// </summary>
internal static class DeepStack
{
    /// <summary>The levels of nesting a program may have, which every pass can follow on this stack.</summary>
    public const int MaxDepth = 25_000;

    /// <summary>
    /// The rules of the grammar that may be open inside of each other while parsing. Lua itself ends
    /// at 200 brackets or blocks inside of each other, which are at most four rules each.
    /// </summary>
    public const int MaxOpenRules = 8_000;

    /// <summary>The brackets that may be open inside of each other.</summary>
    public const int MaxOpenBrackets = 1_000;

    private const int StackSize = 256 * 1024 * 1024;

    [ThreadStatic] private static bool _isDeep;

    /// <summary>Calls <paramref name="work"/> and waits for it; an exception it throws is thrown here.</summary>
    public static T Run<T>(Func<T> work)
    {
        if (_isDeep) return work();

        T result = default!;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            _isDeep = true;
            try
            {
                result = work();
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }
        }, StackSize)
        {
            IsBackground = true,
            Name = "nebra compiler",
        };
        thread.Start();
        thread.Join();
        failure?.Throw();
        return result;
    }
}
