using System.Globalization;
using System.Runtime.CompilerServices;
using KeraLua;

namespace Nebra.Runtime.Bindings;

/// <summary>
/// Bidirectional value marshaller between C# and Lua. Handles primitives, strings,
/// nested dictionaries / lists, <see cref="NebraValue"/> trees (tables / classes),
/// CLR delegates (wrapped as Lua functions) and CLR instances of types registered
/// through a <see cref="NebraClass"/> (pushed as userdata with the class's metatable).
/// Every operation takes the Lua state it works on, as a function called in a coroutine
/// finds its arguments on the stack of that coroutine and has to leave its results there.
/// </summary>
public static class NebraMarshal
{
    private const string NestedTooDeeply = "the value is nested too deeply";

    /// <summary>The form a table is read in when the reader asks for a certain one.</summary>
    private enum TableForm
    {
        Any,
        List,
        Dictionary
    }

    /// <summary>
    /// Pushes <paramref name="value"/> onto the stack of <paramref name="state"/>. For tables and
    /// classes the operation is recursive; for delegates the wrapping function is kept in
    /// <see cref="NebraRuntime.PinnedDelegates"/> so it survives GC. A byte array is a Lua string
    /// of exactly these bytes, text is encoded as UTF-8.
    /// </summary>
    public static void Push(NebraRuntime rt, Lua state, object? value)
    {
        ReserveStack(state, 3);
        switch (value)
        {
            case null:
                state.PushNil();
                return;
            case bool b:
                state.PushBoolean(b);
                return;
            case string s:
                state.PushString(s);
                return;
            case byte[] bytes:
                state.PushBuffer(bytes);
                return;
            case int i:
                state.PushInteger(i);
                return;
            case long l:
                state.PushInteger(l);
                return;
            case short sh:
                state.PushInteger(sh);
                return;
            case byte by:
                state.PushInteger(by);
                return;
            case sbyte sb:
                state.PushInteger(sb);
                return;
            case uint ui:
                state.PushInteger(ui);
                return;
            case ulong ul:
                state.PushInteger((long)ul);
                return;
            case double d:
                state.PushNumber(d);
                return;
            case float f:
                state.PushNumber(f);
                return;
            case decimal dec:
                state.PushNumber((double)dec);
                return;
            case char c:
                state.PushString(c.ToString());
                return;
            case NebraValue lv:
                lv.Push(rt, state);
                return;
            case Delegate del:
                LuaFunctionWrapper.Push(rt, state, LuaFunctionWrapper.WrapStandalone(rt, del.Method.Name, del));
                return;
            case IDictionary<string, object?> dict:
                state.NewTable();
                foreach (var (key, item) in dict)
                {
                    PushField(rt, state, key, item);
                }
                return;
            case System.Collections.IList list:
                state.NewTable();
                for (var i = 0; i < list.Count; i++)
                {
                    Push(rt, state, list[i]);
                    state.RawSetInteger(-2, i + 1);
                }
                return;
        }

        var clr = value.GetType();
        if (TryFindRegistered(rt, clr, out var cls))
        {
            PushUserdata(rt, state, value, cls!.MetaName);
            return;
        }

        throw new InvalidOperationException(
            $"NebraMarshal: cannot push CLR instance of type '{clr.FullName}' - no NebraClass is registered for it.");
    }

    /// <summary>Sets the field <paramref name="key"/> of the table on top of the stack.</summary>
    internal static void PushField(NebraRuntime rt, Lua state, string key, object? value)
    {
        ReserveStack(state, 3);
        state.PushString(key);
        Push(rt, state, value);
        state.RawSet(-3);
    }

    /// <summary>
    /// Reads the Lua value at <paramref name="idx"/> and converts it to
    /// <paramref name="expected"/>. Pass <c>typeof(object)</c> for a generic read
    /// that returns primitives / Dictionary / List / the CLR instance directly.
    /// Throws an <see cref="ArgumentException"/> naming both types when the value does not fit.
    /// </summary>
    public static object? Read(NebraRuntime rt, Lua state, int idx, Type expected)
    {
        if (expected == typeof(object)) return ReadAny(rt, state, idx);

        var underlying = Nullable.GetUnderlyingType(expected) ?? expected;
        if (state.IsNoneOrNil(idx))
        {
            return expected != underlying ? null : throw Mismatch(state, idx, underlying);
        }

        if (underlying == typeof(bool)) return state.ToBoolean(idx);
        if (underlying == typeof(string)) return ReadString(state, idx) ?? throw Mismatch(state, idx, underlying);
        if (underlying == typeof(byte[])) return ReadBytes(state, idx) ?? throw Mismatch(state, idx, underlying);
        if (underlying == typeof(char)) return ReadString(state, idx) is { Length: > 0 } text ? text[0] : throw Mismatch(state, idx, underlying);
        if (underlying == typeof(double)) return ReadNumber(state, idx, underlying);
        if (underlying == typeof(float)) return (float)ReadNumber(state, idx, underlying);
        if (underlying == typeof(decimal)) return (decimal)ReadNumber(state, idx, underlying);
        if (IsInteger(underlying)) return Convert.ChangeType(ReadInteger(state, idx, underlying), underlying, CultureInfo.InvariantCulture);

        var form = FormOf(underlying);
        var value = form != TableForm.Any && state.IsTable(idx) ? ReadTable(rt, state, idx, form, []) : ReadAny(rt, state, idx);
        return underlying.IsInstanceOfType(value) ? value : throw Mismatch(state, idx, underlying);
    }

    /// <summary>
    /// Generic Lua to C# read used when no specific target type is available.
    /// Tables become <see cref="List{T}"/> when keyed as a 1..n sequence and
    /// <see cref="Dictionary{TKey,TValue}"/> otherwise, with keys that are no strings turned into
    /// their text. Keys that would get lost this way, as they are not valid UTF-8 or have the text
    /// of another one, are an error. A string that is not valid UTF-8 becomes a byte array. Userdata is unwrapped to
    /// the original CLR instance. Functions, threads and userdata of others are not
    /// representable and yield <c>null</c>.
    /// </summary>
    public static object? ReadAny(NebraRuntime rt, Lua state, int idx)
    {
        return ReadAny(rt, state, idx, []);
    }

    private static object? ReadAny(NebraRuntime rt, Lua state, int idx, HashSet<nint> ancestors)
    {
        switch (state.Type(idx))
        {
            case LuaType.Boolean:
                return state.ToBoolean(idx);
            case LuaType.Number:
                if (state.IsInteger(idx)) return state.ToInteger(idx);
                return state.ToNumber(idx);
            case LuaType.String:
                return ReadText(state.ToBuffer(idx, false));
            case LuaType.Table:
                return ReadTable(rt, state, idx, TableForm.Any, ancestors);
            case LuaType.UserData:
                return ReadUserdata(rt, state, idx);
            default:
                return null;
        }
    }

    private static object ReadText(byte[] bytes)
    {
        return System.Text.Unicode.Utf8.IsValid(bytes) ? System.Text.Encoding.UTF8.GetString(bytes) : bytes;
    }

    /// <summary>Reads a string, or a number as Lua would write it; <c>null</c> for anything else.</summary>
    private static byte[]? ReadBytes(Lua state, int idx)
    {
        return state.Type(idx) is LuaType.String or LuaType.Number ? state.ToBuffer(idx, false) : null;
    }

    private static string? ReadString(Lua state, int idx)
    {
        return ReadBytes(state, idx) is { } bytes ? System.Text.Encoding.UTF8.GetString(bytes) : null;
    }

    private static double ReadNumber(Lua state, int idx, Type expected)
    {
        return state.IsNumber(idx) ? state.ToNumber(idx) : throw Mismatch(state, idx, expected);
    }

    private static long ReadInteger(Lua state, int idx, Type expected)
    {
        return state.IsInteger(idx) ? state.ToInteger(idx) : (long)ReadNumber(state, idx, expected);
    }

    private static bool IsInteger(Type type)
    {
        return Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.UInt64 && !type.IsEnum;
    }

    private static TableForm FormOf(Type type)
    {
        if (typeof(IDictionary<string, object?>).IsAssignableFrom(type)) return TableForm.Dictionary;
        return typeof(IList<object?>).IsAssignableFrom(type) ? TableForm.List : TableForm.Any;
    }

    private static ArgumentException Mismatch(Lua state, int idx, Type expected)
    {
        var name = expected == typeof(string) || expected == typeof(byte[]) || expected == typeof(char) ? "string"
            : expected == typeof(bool) ? "boolean"
            : IsInteger(expected) || expected == typeof(double) || expected == typeof(float) || expected == typeof(decimal) ? "number"
            : FormOf(expected) switch
            {
                TableForm.List => "list",
                TableForm.Dictionary => "table",
                _ => expected.Name
            };

        var type = state.Type(idx);
        return new ArgumentException($"{name} expected, got {(type == LuaType.None ? "no value" : type.ToString().ToLowerInvariant())}");
    }

    /// <summary>
    /// Reads the table at <paramref name="idx"/>. <paramref name="ancestors"/> holds the tables it is
    /// inside of, as one that contains itself has no finite form.
    /// </summary>
    private static object ReadTable(NebraRuntime rt, Lua state, int idx, TableForm form, HashSet<nint> ancestors)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack()) throw new InvalidOperationException(NestedTooDeeply);
        ReserveStack(state, 3);

        var table = state.ToPointer(idx);
        if (!ancestors.Add(table)) throw new InvalidOperationException("the table contains itself");

        var abs = state.AbsIndex(idx);
        var length = SequenceLength(state, abs);
        var isList = form switch
        {
            TableForm.List => length >= 0,
            TableForm.Dictionary => false,
            _ => length > 0
        };
        object result = isList ? ReadList(rt, state, abs, length, ancestors) : ReadDictionary(rt, state, abs, ancestors);

        ancestors.Remove(table);
        return result;
    }

    /// <summary>The number of items when the keys of the table are exactly 1 to n, otherwise -1.</summary>
    private static long SequenceLength(Lua state, int abs)
    {
        var count = 0L;
        var highest = 0L;

        state.PushNil();
        while (state.Next(abs))
        {
            state.Pop(1);
            if (!state.IsInteger(-1) || state.ToInteger(-1) < 1)
            {
                state.Pop(1);
                return -1;
            }

            highest = Math.Max(highest, state.ToInteger(-1));
            count++;
        }

        return highest == count ? count : -1;
    }

    private static List<object?> ReadList(NebraRuntime rt, Lua state, int abs, long length, HashSet<nint> ancestors)
    {
        var list = new List<object?>((int)length);
        for (var i = 1; i <= length; i++)
        {
            state.RawGetInteger(abs, i);
            list.Add(ReadAny(rt, state, -1, ancestors));
            state.Pop(1);
        }

        return list;
    }

    private static Dictionary<string, object?> ReadDictionary(NebraRuntime rt, Lua state, int abs, HashSet<nint> ancestors)
    {
        var dict = new Dictionary<string, object?>();
        state.PushNil();
        while (state.Next(abs))
        {
            if (KeyText(state, -2) is { } key && !dict.TryAdd(key, ReadAny(rt, state, -1, ancestors)))
                throw new InvalidOperationException($"the table has two keys that are written '{key}', a text and another value");
            state.Pop(1);
        }

        return dict;
    }

    private static string? KeyText(Lua state, int idx)
    {
        return state.Type(idx) switch
        {
            LuaType.String => ReadText(state.ToBuffer(idx, false)) as string ?? throw new InvalidOperationException("the table has a key that is not valid UTF-8"),
            LuaType.Number when state.IsInteger(idx) => state.ToInteger(idx).ToString(CultureInfo.InvariantCulture),
            LuaType.Number => state.ToNumber(idx).ToString(CultureInfo.InvariantCulture),
            LuaType.Boolean => state.ToBoolean(idx) ? "true" : "false",
            _ => null
        };
    }

    /// <summary>
    /// Creates a userdata standing for a CLR instance and assigns the named metatable from the
    /// registry. The runtime holds the instance until the metatable's <c>__gc</c> hook installed by
    /// <see cref="NebraClass"/> lets go of it.
    /// </summary>
    internal static void PushUserdata(NebraRuntime rt, Lua state, object instance, string metaName)
    {
        var userdata = state.NewUserData(IntPtr.Size);
        if (state.GetMetaTable(metaName) == LuaType.Nil)
        {
            state.Pop(2);
            throw new InvalidOperationException(
                $"NebraMarshal: metatable '{metaName}' is not registered. Push the NebraClass before pushing instances of it.");
        }

        rt.Instances[userdata] = instance;
        state.SetMetaTable(-2);
    }

    /// <summary>
    /// Returns the CLR instance the userdata at <paramref name="idx"/> stands for, <c>null</c> for
    /// a value that is not one of the runtime's own, such as a file of <c>io</c>.
    /// </summary>
    internal static object? ReadUserdata(NebraRuntime rt, Lua state, int idx)
    {
        return state.Type(idx) == LuaType.UserData ? rt.Instances.GetValueOrDefault(state.ToUserData(idx)) : null;
    }

    /// <summary>
    /// The <c>__gc</c> handler shared by every <see cref="NebraClass"/> metatable. Lets go of the
    /// CLR instance the userdata stood for.
    /// </summary>
    internal static LuaFunction CollectUserdata(NebraRuntime rt)
    {
        return luaPtr =>
        {
            rt.Instances.Remove(Lua.FromIntPtr(luaPtr).ToUserData(1));
            return 0;
        };
    }

    /// <summary>
    /// Makes room on the Lua stack before a nested table is pushed or read; Lua does not check
    /// the few slots it guarantees, so a deep value would otherwise be written past the stack.
    /// </summary>
    private static void ReserveStack(Lua state, int slots)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack() || !state.CheckStack(slots))
            throw new InvalidOperationException(NestedTooDeeply);
    }

    private static bool TryFindRegistered(NebraRuntime rt, Type t, out NebraClass? cls)
    {
        if (rt.ClassRegistry.TryGetValue(t, out cls)) return true;
        for (var bt = t.BaseType; bt != null; bt = bt.BaseType)
        {
            if (rt.ClassRegistry.TryGetValue(bt, out cls)) return true;
        }
        foreach (var iface in t.GetInterfaces())
        {
            if (rt.ClassRegistry.TryGetValue(iface, out cls)) return true;
        }
        cls = null;
        return false;
    }
}
