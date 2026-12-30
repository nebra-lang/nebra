using System.Text;
using KeraLua;

namespace Nebra.Runtime;

/// <summary>A Lua module handed to <c>require</c> from memory.</summary>
/// <param name="Source">The Lua code, as bytes because a Lua file need not be text in any encoding.</param>
/// <param name="ChunkName">The name errors in the code show, starting with <c>@</c> for a file or <c>=</c> for anything else.</param>
public sealed record LuaModule(byte[] Source, string ChunkName)
{
    public LuaModule(string source, string chunkName) : this(Encoding.UTF8.GetBytes(source), chunkName) { }
}

public sealed partial class NebraRuntime
{
    /// <summary>
    /// Lets <c>require</c> ask <paramref name="find"/> for a module before it searches
    /// <c>package.path</c>. It returns <c>null</c> for a name it does not know.
    /// </summary>
    public void AddModuleLoader(Func<string, LuaModule?> find)
    {
        LuaFunction search = pointer =>
        {
            var state = Lua.FromIntPtr(pointer);
            try
            {
                if (find(Encoding.UTF8.GetString(state.ToBuffer(1, false) ?? [])) is not { } module) return 0;

                state.PushBuffer(module.Source);
                state.PushBuffer(Encoding.UTF8.GetBytes(module.ChunkName));
                return 2;
            }
            catch (Exception exception)
            {
                state.PushNil();
                state.PushBuffer(Encoding.UTF8.GetBytes(exception.Message));
                return 2;
            }
        };

        PinnedDelegates.Add(search);
        State.LoadString(ModuleSearcher, "=module loader");
        State.PushCFunction(search);
        State.PCall(1, 0, 0);
    }

    /// <summary>
    /// Sets the global <c>arg</c>, which holds the arguments of a program from index 1 on and its
    /// name at index 0.
    /// </summary>
    public void SetArguments(string program, IReadOnlyList<string> arguments)
    {
        State.CreateTable(arguments.Count, 1);
        State.PushString(program);
        State.RawSetInteger(-2, 0);
        for (var index = 0; index < arguments.Count; index++)
        {
            State.PushString(arguments[index]);
            State.RawSetInteger(-2, index + 1);
        }

        State.SetGlobal("arg");
    }

    private const string ModuleSearcher = """
        local find, load, error = ..., load, error
        table.insert(package.searchers, 2, function(name)
            local source, chunk = find(name)
            if source == nil then return chunk end
            local loader, message = load(source, chunk)
            if loader == nil then error("error loading module '" .. name .. "':\n\t" .. message, 0) end
            return loader, name
        end)
        """;
}
