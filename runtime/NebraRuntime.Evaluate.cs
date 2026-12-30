using KeraLua;

namespace Nebra.Runtime;

/// <summary>
/// What evaluating a chunk gave: the text of every value it returned, or the error that ended it.
/// </summary>
/// <param name="Values">The returned values, converted the way <c>tostring</c> does.</param>
/// <param name="IsNil">Whether there is no value to show, because nothing or only nil was returned.</param>
/// <param name="Error">The error, or <c>null</c> when the chunk ran to its end.</param>
public sealed record Evaluation(IReadOnlyList<string> Values, bool IsNil, string? Error);

public sealed partial class NebraRuntime
{
    private const long GlobalTable = 2;

    private int? _tostring;

    /// <summary>
    /// Runs <paramref name="luaSource"/> and returns every value it returns. With
    /// <paramref name="moduleName"/> the first value is also stored in <c>package.loaded</c>, so a
    /// later <c>require</c> of that name returns it. Nothing is printed.
    /// </summary>
    public Evaluation Evaluate(string luaSource, string chunkName, string? moduleName = null)
    {
        return Evaluate(new LuaModule(luaSource, chunkName), moduleName);
    }

    /// <inheritdoc cref="Evaluate(string, string, string)"/>
    public Evaluation Evaluate(LuaModule module, string? moduleName = null)
    {
        KeepTostring();
        var top = State.GetTop();
        try
        {
            if (State.LoadBuffer(module.Source, module.ChunkName) != LuaStatus.OK || State.PCall(0, -1, 0) != LuaStatus.OK)
                return new Evaluation([], true, ErrorText());

            var count = State.GetTop() - top;
            if (moduleName != null) StoreLoadedModule(moduleName, count > 0 ? top + 1 : 0);

            var values = new List<string>(count);
            var isNil = true;
            for (var index = top + 1; index <= top + count; index++)
            {
                if (!State.IsNil(index)) isNil = false;
                if (!TryDescribe(index, out var text)) return new Evaluation([], true, text);
                values.Add(text);
            }

            return new Evaluation(values, isNil, null);
        }
        finally
        {
            State.SetTop(top);
        }
    }

    /// <summary>Whether the global <paramref name="name"/> has a value, whatever a metatable of the globals says.</summary>
    public bool HasGlobal(string name)
    {
        State.RawGetInteger(LuaRegistry.Index, GlobalTable);
        State.PushString(name);
        var type = State.RawGet(-2);
        State.Pop(2);
        return type != LuaType.Nil;
    }

    /// <summary>
    /// The text of the error on top of the stack. A table without a <c>__tostring</c> metamethod
    /// has none, so it is named by what it is instead of by its address.
    /// </summary>
    private string ErrorText()
    {
        var type = State.Type(-1);
        if (type is LuaType.String or LuaType.Number) return State.ToString(-1, false) ?? "";
        if (State.GetMetaField(-1, "__tostring") == LuaType.Nil) return $"(error object is a {State.TypeName(type)} value)";

        State.Pop(1);
        TryDescribe(State.GetTop(), out var text);
        return text;
    }

    /// <summary>Keeps Lua's own <c>tostring</c>, which the evaluated code may replace.</summary>
    private void KeepTostring()
    {
        if (_tostring != null) return;

        State.GetGlobal("tostring");
        _tostring = State.Ref(LuaRegistry.Index);
    }

    /// <summary>
    /// Converts the value at <paramref name="index"/> to text in protected mode, as a
    /// <c>__tostring</c> metamethod may fail. <paramref name="text"/> is then the failure.
    /// </summary>
    private bool TryDescribe(int index, out string text)
    {
        State.RawGetInteger(LuaRegistry.Index, _tostring!.Value);
        State.PushCopy(index);
        var succeeded = State.PCall(1, 1, 0) == LuaStatus.OK;
        text = State.ToString(-1, false) ?? $"(a {State.TypeName(State.Type(-1))} value)";
        State.Pop(1);
        return succeeded;
    }

    private void StoreLoadedModule(string name, int index)
    {
        State.GetGlobal("package");
        State.GetField(-1, "loaded");
        if (index == 0 || State.IsNil(index)) State.PushBoolean(true);
        else State.PushCopy(index);
        State.SetField(-2, name);
        State.Pop(2);
    }
}
