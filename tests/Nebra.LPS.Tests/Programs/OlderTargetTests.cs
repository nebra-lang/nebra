namespace Nebra.LPS.Tests.Programs;

/// <summary>
/// Runs the programs compiled for Lua 5.1 on Lua 5.4, as a library for unknown runtimes is. Left out
/// is what the versions themselves see differently: <c>_ENV</c>, integers too large for a double, the
/// last digit of a square and the global <c>unpack</c> where a program calls it by this name.
/// </summary>
public sealed class OlderTargetTests
{
    private static readonly HashSet<string> DifferentByVersion =
    [
        "library/unpack_from_a_compatibility_module",
        "literals/squares.neb",
        "operators/folded_comparison_of_large_integers.neb",
        "operators/folded_modulo.neb",
        "operators/integer_overflow.neb",
    ];

    public static TheoryData<string> Programs() =>
        new(ProgramTests.Names().Where(name => !name.StartsWith("environment/", StringComparison.Ordinal) && !DifferentByVersion.Contains(name)));

    [Theory]
    [MemberData(nameof(Programs))]
    public void LuaForAnOlderVersionRunsOnTheNewest(string program)
    {
        var problems = LuaProgram.Load(Path.Combine(ProgramTests.Root(), program)).CheckOn("5.4", "5.1");
        Assert.True(problems == "", problems);
    }
}
