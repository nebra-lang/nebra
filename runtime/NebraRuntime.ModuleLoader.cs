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
    /// Lets <c>require</c> find the modules below <paramref name="directories"/> also with
    /// <paramref name="name"/> in front, as if they were installed as a package of that name.
    /// </summary>
    public void AddPackage(string name, IEnumerable<string> directories)
    {
        var roots = directories.ToList();
        AddModuleLoader(module => PathInPackage(name, module) is { } path
            ? roots.SelectMany(root => new[] { Path.Combine(root, path + ".lua"), Path.Combine(root, path, "init.lua") })
                .Where(File.Exists)
                .Select(file => new LuaModule(File.ReadAllBytes(file), "@" + file.Replace('\\', '/')))
                .FirstOrDefault()
            : null);
    }

    /// <summary>The path of <paramref name="module"/> inside the package <paramref name="name"/>, or <c>null</c> when it belongs to another.</summary>
    internal static string? PathInPackage(string name, string module)
    {
        if (module == name) return "init";

        return module.StartsWith(name + "/", StringComparison.Ordinal) ? module[(name.Length + 1)..] : null;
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
