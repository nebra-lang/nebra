using System.Reflection;
using System.Text;
using KeraLua;
using Nebra.Runtime.Bindings;
using Nebra.Runtime.Library;

namespace Nebra.Runtime;

/// <summary>
/// Thin wrapper around an embedded Lua 5.4 interpreter (KeraLua) used to execute
/// Nebra-transpiled Lua code directly from the <c>nebra run</c> command. Instances of
/// this class own a native Lua state - dispose them to free it.
/// </summary>
public sealed partial class NebraRuntime : IDisposable
{
    /// <summary>
    /// Returns the text of any error value. An object with a <c>message</c>, such as an instance of an
    /// error class, is shown by it, as the address Lua prints for a table tells nothing.
    /// </summary>
    private const string ErrorTextSource = """
        local type, tostring, pcall, getmetatable = type, tostring, pcall, getmetatable
        local function textOf(value)
            local kind, metatable, name = type(value), getmetatable(value), nil
            if kind == "string" or kind == "number" then return tostring(value) end
            if type(metatable) == "table" then
                if metatable.__tostring ~= nil then return tostring(value) end
                name = type(metatable.__name) == "string" and metatable.__name or nil
            end
            local message = kind == "table" and value.message
            if type(message) == "string" then return name and name .. ": " .. message or message end
            return "(error object is a " .. (name or kind) .. " value)"
        end
        return function(value)
            local succeeded, text = pcall(textOf, value)
            return succeeded and text or "an error of type " .. type(value) .. " whose text cannot be read"
        end
        """;

    /// <summary>Returns a function that writes out what <c>io.write</c> holds back in its buffer.</summary>
    private const string FlushOutputSource = """
        local pcall, output, flush = pcall, io.stdout, io.stdout.flush
        return function() pcall(flush, output) end
        """;

    private const string TranslatedErrorTextSource = """
        local errorText, translate = ...
        return function(value) return translate(errorText(value)) end
        """;

    private const string BeforeExitSource = """
        local before, exit = ..., os.exit
        local error, tointeger, tonumber, type = error, math.tointeger, tonumber, type
        os.exit = function(...)
            local code = ...
            if code ~= nil and type(code) ~= "boolean" and not tointeger(code) then
                local problem = tonumber(code) and "number has no integer representation" or "number expected, got " .. type(code)
                error("bad argument #1 to 'exit' (" .. problem .. ")", 2)
            end
            before(code == nil or code == true or code == 0)
            return exit(...)
        end
        """;

    /// <summary>
    /// Takes away what reaches out of the sandbox and ends code that does not come to an end by
    /// itself. What it prints goes where diagnostics go: the standard output belongs to the
    /// program that is run after the build, or to the protocol of the language server.
    /// </summary>
    private const string SandboxSource = """
        local write, sethook, time = ..., debug.sethook, os.time
        local pack, concat, tostring, error = table.pack, table.concat, tostring, error
        local seconds, started = 5, time()
        print = function(...)
            local values = pack(...)
            for index = 1, values.n do values[index] = tostring(values[index]) end
            write(concat(values, "\t"))
        end
        sethook(function()
            if time() - started > seconds then error("it runs for more than " .. seconds .. " seconds", 2) end
        end, "", 1000000)
        for _, name in ipairs({ "io", "os", "package", "require", "dofile", "loadfile", "load", "loadstring", "debug" }) do
            _G[name] = nil
        end
        """;

    private const string HelperName = "=[nebra]";

    private readonly int _errorText;
    private readonly int? _flushOutput;
    private bool _disposed;

    /// <summary>
    /// Underlying KeraLua state. Exposed to the binding helpers in
    /// <c>Nebra.Runtime.Bindings</c> so they can push/read values directly.
    /// </summary>
    internal Lua State { get; }

    /// <summary>
    /// Holds strong references to every <see cref="LuaFunction"/> delegate that has been
    /// pushed into Lua. Without this list the GC would collect them and the next call
    /// from Lua would crash the runtime.
    /// </summary>
    internal readonly List<LuaFunction> PinnedDelegates = [];

    /// <summary>The CLR instances scripts hold a userdata of, by the address of the userdata.</summary>
    internal readonly Dictionary<nint, object> Instances = [];

    /// <summary>
    /// Maps a CLR <see cref="Type"/> to the <see cref="Bindings.NebraClass"/> that was
    /// registered for it. Used by the marshaller to push a CLR instance back into Lua
    /// as the correct userdata with the right metatable.
    /// </summary>
    internal readonly Dictionary<Type, Bindings.NebraClass> ClassRegistry = new();

    /// <summary>Rewrites an error before it is printed, such as to point at the original source.</summary>
    public Func<string, string>? ErrorTranslator { get; set; }

    /// <summary>The command errors are reported under.</summary>
    public string Command { get; init; } = "nebra run";

    public NebraRuntime() : this(sandboxed: false) { }

    private NebraRuntime(bool sandboxed)
    {
        State = new Lua { Encoding = Encoding.UTF8 };
        State.OpenLibs();
        _errorText = LoadHelper(ErrorTextSource);
        if (sandboxed)
        {
            ApplySandbox();
            return;
        }

        if (!OperatingSystem.IsWindows()) PosixLibrary.Install(State);
        _flushOutput = LoadHelper(FlushOutputSource);
        LoadNebraLibrary();
        BeforeExit(_ => LiveDisplay.LeaveAll());
    }

    /// <summary>Runs a chunk that returns a function and returns the reference the function is kept under.</summary>
    private int LoadHelper(string source)
    {
        if (State.LoadString(source, HelperName) != LuaStatus.OK || State.PCall(0, 1, 0) != LuaStatus.OK)
            throw new InvalidOperationException(State.ToString(-1, false));
        return State.Ref(LuaRegistry.Index);
    }

    /// <summary>Pushes the function that writes out what <c>io.write</c> holds back, nil in a sandbox.</summary>
    internal void PushFlushOutput(Lua state)
    {
        if (_flushOutput is { } reference) state.RawGetInteger(LuaRegistry.Index, reference);
        else state.PushNil();
    }

    /// <summary>
    /// Writes out what the script wrote with <c>io.write</c>, which Lua holds back in a buffer of
    /// its own, so that it appears before what the host writes next.
    /// </summary>
    public void FlushOutput()
    {
        if (_flushOutput == null) return;
        PushFlushOutput(State);
        if (State.PCall(0, 0, 0) != LuaStatus.OK) State.Pop(1);
    }

    /// <summary>
    /// Leaves the terminal the way the next message can be written to it: below what the script has
    /// written so far, on a line of its own.
    /// </summary>
    public void FinishOutput()
    {
        FlushOutput();
        LiveDisplay.LeaveAll();
        Terminal.StartLine();
    }

    /// <summary>Hands the script its command line as the global list <c>arg</c>, empty without arguments.</summary>
    public void SetArguments(IEnumerable<string> arguments) => this.SetGlobal("arg", arguments.ToList());

    /// <summary>
    /// Runs <paramref name="action"/> when the script ends the process with <c>os.exit</c>, with
    /// whether that reports a success.
    /// </summary>
    public void BeforeExit(Action<bool> action)
    {
        if (State.LoadString(BeforeExitSource, HelperName) != LuaStatus.OK) throw new InvalidOperationException(PopError());
        NebraMarshal.Push(this, State, action);
        if (State.PCall(1, 0, 0) != LuaStatus.OK) throw new InvalidOperationException(PopError());
    }

    /// <summary>
    /// Sets the global <paramref name="name"/> to a function that returns the text an error value
    /// would be reported with, including the positions <see cref="ErrorTranslator"/> finds.
    /// </summary>
    public void ExposeErrorText(string name)
    {
        if (State.LoadString(TranslatedErrorTextSource, HelperName) != LuaStatus.OK) throw new InvalidOperationException(PopError());
        State.RawGetInteger(LuaRegistry.Index, _errorText);
        NebraMarshal.Push(this, State, (Func<string, string>)Translated);
        if (State.PCall(2, 1, 0) != LuaStatus.OK) throw new InvalidOperationException(PopError());
        State.SetGlobal(name);
    }

    private string Translated(string error) => ErrorTranslator?.Invoke(error) ?? error;

    /// <summary>Takes the error value from the top of the stack and returns its text.</summary>
    private string PopError()
    {
        State.RawGetInteger(LuaRegistry.Index, _errorText);
        State.Insert(-2);
        var error = State.PCall(1, 1, 0) == LuaStatus.OK ? State.ToString(-1, false) : null;
        State.Pop(1);
        return error ?? "unknown error";
    }

    /// <summary>Reports the error value on top of the stack, below what the script has written so far.</summary>
    private void ReportError(string kind)
    {
        var error = Translated(PopError());
        FinishOutput();
        Console.Error.WriteLine($"{Command}: {kind}: {error}");
    }

    /// <summary>
    /// Creates a restricted runtime suitable for executing annotation plugins at compile time.
    /// Disables <c>io</c>, <c>os</c>, <c>package</c>, <c>require</c> and other globals that
    /// could escape the sandbox, while leaving pure Lua (string/math/table/coroutine) intact.
    /// Code that runs for too long ends with an error.
    /// The <c>ir</c> helper module is pre-loaded as a global so annotation scripts can build
    /// new IR nodes ergonomically.
    /// </summary>
    public static NebraRuntime CreateSandboxed()
    {
        var rt = new NebraRuntime(sandboxed: true);
        rt.LoadEmbeddedHelpers();
        return rt;
    }

    private void ApplySandbox()
    {
        if (State.LoadString(SandboxSource, HelperName) != LuaStatus.OK) throw new InvalidOperationException(PopError());
        NebraMarshal.Push(this, State, (Action<string>)Console.Error.WriteLine);
        if (State.PCall(1, 0, 0) != LuaStatus.OK) throw new InvalidOperationException(PopError());
    }

    private void LoadEmbeddedHelpers()
    {
        var asm = typeof(NebraRuntime).Assembly;
        var resourceName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("ir_helpers.lua", StringComparison.OrdinalIgnoreCase));
        if (resourceName == null) return;
        using var stream = asm.GetManifestResourceStream(resourceName);
        if (stream == null) return;
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();
        LoadAndRun(source, "ir_helpers");
    }

    /// <summary>
    /// Adds the globals the Lua <paramref name="version"/>, written as in <c>nebra.toml</c>, has and
    /// the embedded one lacks, for a program that is compiled for it.
    /// </summary>
    public void AddGlobalsOf(string version) => OlderGlobals.Install(State, version);

    private void LoadNebraLibrary()
    {
        this.RegisterClass(NebraClass.FromReflection<HTTP>());
        this.RegisterClass(NebraClass.FromReflection<JSON>());
        this.RegisterClass(NebraClass.FromReflection<FS>());
        this.RegisterClass(NebraClass.FromReflection<ConsoleLib>());
        this.RegisterClass(NebraClass.FromReflection<Project>());
        this.RegisterClassHidden(NebraClass.FromReflection<Spinner>("Spinner"));
        this.RegisterClassHidden(NebraClass.FromReflection<ProgressBar>("ProgressBar"));
    }
    
    /// <summary>
    /// Extends Lua's <c>package.path</c> so that <c>require("foo/bar")</c> and
    /// <c>require("foo.bar")</c> find <c>&lt;dir&gt;/foo/bar.lua</c> and
    /// <c>&lt;dir&gt;/foo/bar/init.lua</c>. Accepts any number of root directories
    /// and prepends them to the existing path in order.
    /// </summary>
    public void AddPackagePath(params string[] roots)
    {
        foreach (var root in roots.Reverse())
        {
            if (string.IsNullOrEmpty(root)) continue;
            var normalized = root.Replace('\\', '/').TrimEnd('/');
            var entry = $"{normalized}/?.lua;{normalized}/?/init.lua";

            State.GetGlobal("package");
            State.GetField(-1, "path");
            var existing = State.ToString(-1, false) ?? "";
            State.Pop(1);

            State.PushString(entry + ";" + existing);
            State.SetField(-2, "path");
            State.Pop(1);
        }
    }

    /// <summary>
    /// Registers a Lua module under <c>package.preload[name]</c> from a source string.
    /// After this call, generated <c>require(name)</c> resolves to the supplied source
    /// without touching <c>package.path</c>. Used by <c>nebra test</c> for the built-in
    /// <c>nebra:test</c> module.
    /// </summary>
    public bool RegisterModule(string name, string luaSource)
    {
        var loadStatus = State.LoadString(luaSource, name);
        if (loadStatus != LuaStatus.OK)
        {
            ReportError($"failed to load module '{name}'");
            return false;
        }

        State.GetGlobal("package");
        State.GetField(-1, "preload");
        State.PushCopy(-3);
        State.SetField(-2, name);
        State.Pop(3);
        return true;
    }

    /// <summary>
    /// Convenience wrapper that reads an embedded resource from the given assembly
    /// (named <paramref name="resourceName"/>, or so behind the namespace the build puts
    /// in front) and feeds it to <see cref="RegisterModule"/>. Returns <c>false</c> if the
    /// resource is missing or the source fails to load.
    /// </summary>
    public bool RegisterEmbeddedModule(string moduleName, Assembly asm, string resourceName)
    {
        var found = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n == resourceName || n.EndsWith("." + resourceName, StringComparison.Ordinal));
        if (found == null) return false;

        using var stream = asm.GetManifestResourceStream(found);
        if (stream == null) return false;
        using var reader = new StreamReader(stream);
        return RegisterModule(moduleName, reader.ReadToEnd());
    }

    private static string EscapeLuaString(string s)
    {
        return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";
    }

    /// <summary>
    /// Runs a Lua source string as the entry script. The <paramref name="chunkName"/>
    /// is used in error messages / stack traces. Returns <c>true</c> on success and
    /// prints any runtime error to stderr on failure.
    /// </summary>
    public bool RunChunk(string luaSource, string chunkName)
    {
        var loadStatus = State.LoadString(luaSource, chunkName);
        if (loadStatus != LuaStatus.OK)
        {
            ReportError("load error");
            return false;
        }

        var callStatus = State.PCall(0, 0, 0);
        if (callStatus != LuaStatus.OK)
        {
            ReportError("runtime error");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Loads and runs a Lua file from disk via the native <c>luaL_loadfile</c> +
    /// <c>lua_pcall</c> path. Equivalent to <see cref="RunChunk"/> but lets Lua
    /// itself handle file reading so line numbers map directly to the file.
    /// </summary>
    public bool RunFile(string path)
    {
        var loadStatus = State.LoadFile(path);
        if (loadStatus != LuaStatus.OK)
        {
            ReportError("load error");
            return false;
        }

        var callStatus = State.PCall(0, 0, 0);
        if (callStatus != LuaStatus.OK)
        {
            ReportError("runtime error");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Gives a sandboxed runtime a <c>require</c> that serves only the modules handed to it, such
    /// as the helpers an annotation imports. Each module receives a <c>require</c> of its own that
    /// resolves the names it imports through <paramref name="imports"/>, so a relative name means
    /// the file next to the importing one. <paramref name="entry"/> is the file whose imports the
    /// global <c>require</c> resolves. Returns <c>null</c> on success, else the failure.
    /// </summary>
    public string? InstallModules(string entry, IEnumerable<(string File, string Source, string ChunkName)> sources,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> imports)
    {
        State.NewTable();
        foreach (var (file, source, chunkName) in sources)
        {
            var loadStatus = State.LoadString("return function(require) " + source + "\nend", chunkName);
            if (loadStatus != LuaStatus.OK || State.PCall(0, 1, 0) != LuaStatus.OK)
            {
                var error = PopError();
                State.Pop(1);
                return error;
            }

            State.SetField(-2, file);
        }

        State.SetGlobal("__nebra_modules");

        var table = string.Join(", ", imports.Select(importer =>
            $"[{EscapeLuaString(importer.Key)}] = {{ {string.Join(", ", importer.Value.Select(import => $"[{EscapeLuaString(import.Key)}] = {EscapeLuaString(import.Value)}"))} }}"));
        var installer = $$"""
            local loaders, imports, cache = __nebra_modules, { {{table}} }, {}
            __nebra_modules = nil
            local function requireFrom(file)
                return function(name)
                    local target = imports[file] and imports[file][name]
                    if target == nil then
                        error("module '" .. tostring(name) .. "' is not available here", 2)
                    end
                    if cache[target] == nil then
                        cache[target] = loaders[target](requireFrom(target))
                        if cache[target] == nil then cache[target] = true end
                    end
                    return cache[target]
                end
            end
            require = requireFrom({{EscapeLuaString(entry)}})
            """;
        return LoadAndRun(installer, "modules");
    }

    /// <summary>
    /// Loads a Lua source chunk and executes it as the module body (so any globals or
    /// functions defined at the top level become visible). Returns <c>null</c> on success
    /// or a string describing the failure.
    /// </summary>
    public string? LoadAndRun(string luaSource, string chunkName)
    {
        var loadStatus = State.LoadString(luaSource, chunkName);
        if (loadStatus != LuaStatus.OK)
        {
            return PopError();
        }

        var callStatus = State.PCall(0, 0, 0);
        if (callStatus != LuaStatus.OK)
        {
            return PopError();
        }

        return null;
    }

    /// <summary>
    /// Loads a compiled Nebra module, executes it and makes its export
    /// <paramref name="exportName"/> available as a global of that name, so
    /// <see cref="CallGlobalFunction"/> reaches it. Returns <c>null</c> on success or a string
    /// describing the failure.
    /// </summary>
    public string? LoadExport(string luaSource, string chunkName, string exportName)
    {
        var top = State.GetTop();
        if (State.LoadString(luaSource, chunkName) != LuaStatus.OK || State.PCall(0, 1, 0) != LuaStatus.OK)
        {
            var error = PopError();
            State.SetTop(top);
            return error;
        }

        if (State.IsTable(-1))
        {
            State.GetField(-1, exportName);
            State.SetGlobal(exportName);
        }

        State.SetTop(top);
        return null;
    }

    /// <summary>
    /// Calls a global function by name with the given arguments (serialized C# object trees -
    /// <see cref="Dictionary{TKey,TValue}"/> / <see cref="List{T}"/> / primitives). Returns the
    /// first return value converted back to the same shape, or sets <paramref name="error"/>
    /// if the call failed.
    /// </summary>
    public object? CallGlobalFunction(string funcName, object?[] args, out string? error)
    {
        error = null;
        var top = State.GetTop();
        try
        {
            var t = State.GetGlobal(funcName);
            if (t != LuaType.Function)
            {
                State.SetTop(top);
                error = $"global '{funcName}' is not a function (got {t}).";
                return null;
            }

            foreach (var arg in args) NebraMarshal.Push(this, State, arg);

            var status = State.PCall(args.Length, 1, 0);
            if (status != LuaStatus.OK)
            {
                error = PopError();
                State.SetTop(top);
                return null;
            }

            var result = NebraMarshal.ReadAny(this, State, -1);
            State.SetTop(top);
            return result;
        }
        catch (Exception ex)
        {
            State.SetTop(top);
            error = ex.Message;
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        LiveDisplay.LeaveAll();
        State.Dispose();
    }
}
