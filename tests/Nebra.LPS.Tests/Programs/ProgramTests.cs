using System.Runtime.CompilerServices;

namespace Nebra.LPS.Tests.Programs;

/// <summary>
/// Compiles and runs every program in <c>test/programs</c> on one Lua target, as written, mangled
/// and minified. A new program there needs nothing else; see <see cref="LuaProgram"/> for how it
/// states what it prints and which diagnostics it causes. Each target is a class of its own, so
/// they run at the same time.
/// </summary>
public abstract class ProgramTests(string target)
{
    internal static string Root([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../../../test/programs"));

    public static TheoryData<string> Programs() => new(Names());

    /// <summary>The files and directories that hold a program, relative to <c>test/programs</c>.</summary>
    internal static IEnumerable<string> Names()
    {
        var programs = Directory.EnumerateDirectories(Root(), "*", SearchOption.AllDirectories).Where(directory => File.Exists(Path.Combine(directory, "main.neb")))
            .Concat(Directory.EnumerateFiles(Root(), "*.neb", SearchOption.AllDirectories).Where(file => !IsPartOfDirectory(file)));
        return programs.Select(program => Path.GetRelativePath(Root(), program).Replace('\\', '/')).Order(StringComparer.Ordinal);
    }

    private static bool IsPartOfDirectory(string file)
    {
        for (var directory = Path.GetDirectoryName(file)!; directory != Root(); directory = Path.GetDirectoryName(directory)!)
            if (File.Exists(Path.Combine(directory, "main.neb"))) return true;
        return false;
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void AProgramDoesWhatItSays(string program)
    {
        var problems = LuaProgram.Load(Path.Combine(Root(), program)).Check(target);
        Assert.True(problems == "", problems);
    }
}

public sealed class Lua51ProgramTests() : ProgramTests("5.1");

public sealed class Lua52ProgramTests() : ProgramTests("5.2");

public sealed class Lua53ProgramTests() : ProgramTests("5.3");

public sealed class Lua54ProgramTests() : ProgramTests("5.4");

public sealed class LuaJitProgramTests() : ProgramTests("jit");
