using Nebra.LPS.Tests.Programs.Random;

namespace Nebra.LPS.Tests.Programs;

/// <summary>
/// Compiles programs nobody wrote and compares what they print with what they mean. Set
/// <c>NEBRA_TEST_SEEDS</c> to a range such as <c>1000-1999</c> to try others than the usual ones.
/// </summary>
public abstract class RandomProgramTests(string target)
{
    private const string UnreachableCode = "W1005";

    public static TheoryData<int> Seeds()
    {
        var range = (Environment.GetEnvironmentVariable("NEBRA_TEST_SEEDS") ?? "1-40").Split('-').Select(int.Parse).ToArray();
        return new TheoryData<int>(Enumerable.Range(range[0], range[^1] - range[0] + 1));
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void ARandomProgramDoesWhatItMeans(int seed)
    {
        var files = RandomProgram.Create(seed);
        var problems = LuaProgram.Of(files).Check(target, UnreachableCode);
        Assert.True(problems == "", $"{problems}\n\n{string.Join("\n\n", files.Select(file => $"-- {file.Name}\n{file.Source}"))}");
    }
}

public sealed class RandomProgramGeneratorTests
{
    /// <summary>The first attempt for this seed assigns a function that calls itself to a variable.</summary>
    [Fact]
    public void AProgramCallingItselfWithoutEndIsReplacedByAnother()
    {
        Assert.EndsWith("--> end\n", RandomProgram.Create(21009)[^1].Source);
    }
}

public sealed class Lua51RandomProgramTests() : RandomProgramTests("5.1");

public sealed class Lua52RandomProgramTests() : RandomProgramTests("5.2");

public sealed class Lua53RandomProgramTests() : RandomProgramTests("5.3");

public sealed class Lua54RandomProgramTests() : RandomProgramTests("5.4");

public sealed class LuaJitRandomProgramTests() : RandomProgramTests("jit");
