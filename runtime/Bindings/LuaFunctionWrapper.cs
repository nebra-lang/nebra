using System.Reflection;
using KeraLua;

namespace Nebra.Runtime.Bindings;

/// <summary>
/// Builds <see cref="LuaFunction"/> closures that adapt CLR methods to Lua's calling
/// convention. Each wrapper reads its arguments off the stack of the calling Lua state via
/// <see cref="NebraMarshal.Read"/>, invokes the target via reflection, and pushes the
/// return value back. A wrapper never raises a Lua error itself, as that would jump across
/// the frames of the CLR and leave it broken: it returns whether the call succeeded, followed
/// by the result or the message, and a Lua function around it raises the error.
/// </summary>
internal static class LuaFunctionWrapper
{
    /// <summary>
    /// Makes the Lua function that is visible to scripts from one wrapper. The error names the
    /// position of the call, and <c>flush</c> is there for functions that write to the terminal.
    /// </summary>
    private const string RaiserSource = """
        local callback, flush = ...
        local error = error
        local function finish(succeeded, ...)
            if succeeded then return ... end
            error((...), 2)
        end
        return function(...)
            if flush then flush() end
            return finish(callback(...))
        end
        """;

    /// <summary>
    /// Pushes <paramref name="callback"/>, which was built by this class, as a function scripts can
    /// call. With <paramref name="flushesOutput"/> what <c>io.write</c> holds back is written first.
    /// </summary>
    public static void Push(NebraRuntime rt, Lua state, LuaFunction callback, bool flushesOutput = false)
    {
        rt.PinnedDelegates.Add(callback);
        if (state.LoadString(RaiserSource, "=[nebra]") != LuaStatus.OK)
            throw new InvalidOperationException(state.ToString(-1, false));

        state.PushCFunction(callback);
        if (flushesOutput) rt.PushFlushOutput(state);
        else state.PushNil();

        if (state.PCall(2, 1, 0) != LuaStatus.OK)
            throw new InvalidOperationException(state.ToString(-1, false));
    }

    /// <summary>
    /// Wraps a free-standing delegate (used for global functions, static class
    /// members, and table function fields). All Lua arguments map 1:1 onto the
    /// delegate's parameters starting at stack index 1.
    /// </summary>
    public static LuaFunction WrapStandalone(NebraRuntime rt, string name, Delegate del)
    {
        return WrapMethod(rt, name, del.Method, del.Target);
    }

    /// <summary>
    /// Wraps a static <see cref="MethodInfo"/> reflected from a CLR class. Behaves
    /// the same as <see cref="WrapStandalone"/> but invokes the method directly
    /// instead of going through a pre-built delegate.
    /// </summary>
    public static LuaFunction WrapStaticMethod(NebraRuntime rt, string name, MethodInfo method)
    {
        return WrapMethod(rt, name, method, null);
    }

    /// <summary>
    /// Wraps an instance method bound through reflection (a <see cref="MethodInfo"/>
    /// on the owning CLR type). Lua call site is <c>obj:method(args)</c>; arg 1 is
    /// the userdata <c>self</c>, args 2..N+1 map onto the method's parameters.
    /// </summary>
    public static LuaFunction WrapInstanceMethod(NebraRuntime rt, NebraClass owner, string name, MethodInfo method)
    {
        var parameters = method.GetParameters();
        return Wrap(rt, method.ReturnType, state =>
        {
            var self = ReadSelf(rt, state, owner, name);
            return method.Invoke(self, ReadArguments(rt, state, name, parameters, 2));
        });
    }

    /// <summary>
    /// Wraps an instance method supplied as a delegate where the first parameter is
    /// the <c>self</c> instance (e.g. <c>Func&lt;T, int, string&gt;</c>). Reads
    /// <c>self</c> from arg 1, the remaining params from arg 2..N+1.
    /// </summary>
    public static LuaFunction WrapInstanceDelegate(NebraRuntime rt, NebraClass owner, string name, Delegate del)
    {
        var method = del.Method;
        var parameters = method.GetParameters();
        if (parameters.Length == 0)
            throw new ArgumentException(
                $"Instance delegate for class '{owner.Name}' must take 'self' as its first parameter.");

        return Wrap(rt, method.ReturnType, state =>
        {
            var self = ReadSelf(rt, state, owner, name);
            return method.Invoke(del.Target, [self, .. ReadArguments(rt, state, name, parameters[1..], 2)]);
        });
    }

    /// <summary>
    /// Wraps the <c>new</c> constructor entry of a class. Reads ctor args starting
    /// at <paramref name="firstIndex"/> (1 for <c>Class.new(...)</c>, 2 for
    /// <c>Class(...)</c> via the <c>__call</c> metamethod which receives the class
    /// table as arg 1).
    /// </summary>
    public static LuaFunction WrapConstructor(NebraRuntime rt, NebraClass owner, CtorEntry ctor, int firstIndex)
    {
        return Wrap(rt, typeof(object), state => ctor.Invoker(ReadArguments(rt, state, owner.Name, ctor.Parameters, firstIndex)));
    }

    private static LuaFunction WrapMethod(NebraRuntime rt, string name, MethodInfo method, object? target)
    {
        var parameters = method.GetParameters();
        return Wrap(rt, method.ReturnType, state => method.Invoke(target, ReadArguments(rt, state, name, parameters, 1)));
    }

    private static LuaFunction Wrap(NebraRuntime rt, Type returnType, Func<Lua, object?> call)
    {
        return luaPtr =>
        {
            var state = Lua.FromIntPtr(luaPtr);
            try
            {
                var result = call(state);
                state.PushBoolean(true);
                if (returnType == typeof(void)) return 1;

                NebraMarshal.Push(rt, state, result);
                return 2;
            }
            catch (Exception exception)
            {
                state.SetTop(0);
                state.PushBoolean(false);
                state.PushString(MessageOf(exception));
                return 2;
            }
        };
    }

    private static object ReadSelf(NebraRuntime rt, Lua state, NebraClass owner, string name)
    {
        var self = NebraMarshal.ReadUserdata(rt, state, 1);
        return self != null && (owner.ClrType == null || owner.ClrType.IsInstanceOfType(self))
            ? self
            : throw new ArgumentException($"'{name}' has to be called with ':' on a {owner.Name}");
    }

    /// <summary>
    /// Reads the arguments starting at the stack index <paramref name="firstIndex"/>. An optional
    /// one that is missing or nil takes its default.
    /// </summary>
    private static object?[] ReadArguments(NebraRuntime rt, Lua state, string function, ParameterInfo[] parameters, int firstIndex)
    {
        var arguments = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var index = firstIndex + i;
            if (parameters[i].HasDefaultValue && state.IsNoneOrNil(index))
            {
                arguments[i] = parameters[i].DefaultValue;
                continue;
            }

            try
            {
                arguments[i] = NebraMarshal.Read(rt, state, index, parameters[i].ParameterType);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or OverflowException)
            {
                throw new ArgumentException($"bad argument #{i + 1} to '{function}' ({exception.Message})");
            }
        }

        return arguments;
    }

    private static string MessageOf(Exception exception)
    {
        return exception is TargetInvocationException { InnerException: { } inner } ? inner.Message : exception.Message;
    }
}
