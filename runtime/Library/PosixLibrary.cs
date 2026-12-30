using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using KeraLua;

namespace Nebra.Runtime.Library;

/// <summary>
/// What <c>io</c> and <c>os</c> of the embedded Lua lack on Linux and macOS, where it is built from
/// plain C: <c>io.popen</c>, the exit status of <c>os.execute</c>, and an <c>os.tmpname</c> whose
/// file nobody else can take. They do what those of the Lua interpreter do.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static class PosixLibrary
{
    /// <summary>Checks the arguments, since a function of the CLR cannot raise an error of Lua.</summary>
    private const string Source = """
        local popen, execute, tmpname = ...
        local error, type = error, type
        local function requireText(value, position, name)
            if type(value) == "string" or type(value) == "number" then return end
            error("bad argument #" .. position .. " to '" .. name .. "' (string expected, got " .. type(value) .. ")", 3)
        end
        io.popen = function(command, mode)
            requireText(command, 1, "popen")
            if mode == nil then mode = "r" end
            requireText(mode, 2, "popen")
            if mode ~= "r" and mode ~= "w" then error("bad argument #2 to 'popen' (invalid mode)", 2) end
            return popen(command, mode)
        end
        os.execute = function(command)
            if command ~= nil then requireText(command, 1, "execute") end
            return execute(command)
        end
        os.tmpname = function()
            return tmpname() or error("unable to generate a unique filename", 2)
        end
        """;

    /// <summary>The metatable of the files of Lua, whose userdata holds a <c>FILE *</c> and the function that closes it.</summary>
    private const string FileMetatable = "FILE*";

    private const int BrokenPipeSignal = 13;
    private const int DefaultAction = 0;
    private const int Failure = -1;
    private const int MostNames = 100;

    private static readonly LuaFunction OpenProgramFunction = OpenProgram;
    private static readonly LuaFunction CloseProgramFunction = CloseProgram;
    private static readonly LuaFunction ExecuteFunction = Execute;
    private static readonly LuaFunction TemporaryNameFunction = TemporaryName;

    /// <summary>Replaces the functions in the libraries of <paramref name="state"/>.</summary>
    public static void Install(Lua state)
    {
        if (state.LoadString(Source, "=[nebra]") != LuaStatus.OK) throw new InvalidOperationException(state.ToString(-1, false));

        state.PushCFunction(OpenProgramFunction);
        state.PushCFunction(ExecuteFunction);
        state.PushCFunction(TemporaryNameFunction);
        if (state.PCall(3, 0, 0) != LuaStatus.OK) throw new InvalidOperationException(state.ToString(-1, false));
    }

    private static int OpenProgram(nint pointer)
    {
        var state = Lua.FromIntPtr(pointer);
        var command = NativeText(state, 1);
        var mode = NativeText(state, 2);
        var stream = state.NewUserData(2 * nint.Size);
        Marshal.WriteIntPtr(stream, 0);
        Marshal.WriteIntPtr(stream, nint.Size, 0);
        state.SetMetaTable(FileMetatable);

        _ = Flush(0);
        var file = WithBrokenPipeSignal(() => Open(command, mode));
        if (file == 0) return PushError(state, Marshal.GetLastPInvokeError(), state.ToString(1));

        Marshal.WriteIntPtr(stream, file);
        Marshal.WriteIntPtr(stream, nint.Size, Marshal.GetFunctionPointerForDelegate(CloseProgramFunction));
        return 1;
    }

    private static int CloseProgram(nint pointer)
    {
        var state = Lua.FromIntPtr(pointer);
        return PushStatus(state, Close(Marshal.ReadIntPtr(state.ToUserData(1))));
    }

    private static int Execute(nint pointer)
    {
        var state = Lua.FromIntPtr(pointer);
        if (!state.IsNoneOrNil(1))
        {
            var command = NativeText(state, 1);
            return PushStatus(state, WithBrokenPipeSignal(() => RunCommand(command)));
        }

        state.PushBoolean(RunCommand(null) != 0);
        return 1;
    }

    private static int TemporaryName(nint pointer)
    {
        var state = Lua.FromIntPtr(pointer);
        for (var attempt = 0; attempt < MostNames; attempt++)
        {
            var path = "/tmp/lua_" + Guid.NewGuid().ToString("N")[..6];
            try
            {
                using var file = new FileStream(path, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                });
                state.PushString(path);
                return 1;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
                break;
            }
        }

        state.PushNil();
        return 1;
    }

    private static byte[] NativeText(Lua state, int index) => [.. state.ToBuffer(index), 0];

    /// <summary>
    /// Runs <paramref name="start"/> while the signal of a broken pipe does what it does by default.
    /// .NET ignores it, and a command started then could not end by it, as those in a pipe do.
    /// </summary>
    private static T WithBrokenPipeSignal<T>(Func<T> start)
    {
        var action = SetSignalAction(BrokenPipeSignal, DefaultAction);
        try
        {
            return start();
        }
        finally
        {
            var error = Marshal.GetLastPInvokeError();
            _ = SetSignalAction(BrokenPipeSignal, action);
            Marshal.SetLastPInvokeError(error);
        }
    }

    /// <summary>
    /// Pushes how a command ended: whether it succeeded, <c>exit</c> or <c>signal</c>, and its exit
    /// code or the number of the signal, which <paramref name="status"/> holds as <c>wait</c> gives them.
    /// </summary>
    private static int PushStatus(Lua state, int status)
    {
        if (status == Failure) return PushError(state, Marshal.GetLastPInvokeError(), null);

        var signal = status & 0x7f;
        if (status == 0) state.PushBoolean(true);
        else state.PushNil();
        state.PushString(signal == 0 ? "exit" : "signal");
        state.PushInteger(signal == 0 ? (status >> 8) & 0xff : signal);
        return 3;
    }

    private static int PushError(Lua state, int error, string? subject)
    {
        var message = Marshal.GetPInvokeErrorMessage(error);
        state.PushNil();
        state.PushString(subject == null ? message : $"{subject}: {message}");
        state.PushInteger(error);
        return 3;
    }

    [DllImport("libc", EntryPoint = "popen", SetLastError = true)]
    private static extern nint Open(byte[] command, byte[] mode);

    [DllImport("libc", EntryPoint = "pclose", SetLastError = true)]
    private static extern int Close(nint file);

    [DllImport("libc", EntryPoint = "fflush")]
    private static extern int Flush(nint file);

    [DllImport("libc", EntryPoint = "system", SetLastError = true)]
    private static extern int RunCommand(byte[]? command);

    [DllImport("libc", EntryPoint = "signal")]
    private static extern nint SetSignalAction(int signal, nint action);
}
