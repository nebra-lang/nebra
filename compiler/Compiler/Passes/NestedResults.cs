using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Remembers what a question about two types answered while the same question is asked about the parts of larger
/// types. A type that holds others many times over would ask about each of them again at every place, twice as
/// often with every level. Only deeply nested types are remembered, and only until the outermost question is
/// answered, since classes may still get members between two of them.
/// </summary>
internal sealed class NestedResults<TResult>
{
    private const int RememberedDepth = 6;

    private readonly Dictionary<(TypID, TypID), TResult> _known = [];
    private int _depth;

    /// <summary>The answer of <paramref name="ask"/> for <paramref name="types"/>, or the one it gave before.</summary>
    public TResult Within((TypID, TypID) types, Func<TResult> ask)
    {
        var isRemembered = _depth >= RememberedDepth;
        if (isRemembered && _known.TryGetValue(types, out var known)) return known;

        _depth++;
        try
        {
            var answer = ask();
            if (isRemembered) _known[types] = answer;
            return answer;
        }
        finally
        {
            _depth--;
            if (_depth == 0) _known.Clear();
        }
    }
}
