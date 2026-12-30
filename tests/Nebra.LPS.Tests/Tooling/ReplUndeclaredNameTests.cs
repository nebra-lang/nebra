using Nebra.Configuration;
using Nebra.Repl;

namespace Nebra.LPS.Tests.Tooling;

/// <summary>
/// Names without a declaration in the REPL: a member of the enum expected there, a global of the
/// session, or a mistake, as in a file.
/// </summary>
public sealed class ReplUndeclaredNameTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("nebra-repl").FullName;
    private readonly ReplSession _session;

    public ReplUndeclaredNameTests() => _session = new ReplSession(new Config { ProjectRoot = _root }, _root);

    public void Dispose()
    {
        _session.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>Runs inputs that must succeed and returns the values of the last one.</summary>
    private string Values(params string[] inputs)
    {
        var values = "";
        foreach (var input in inputs)
        {
            var result = _session.Evaluate(input);
            Assert.True(result.Errors.Count == 0, input + "\n" + string.Join("\n", result.Errors));
            values = string.Join("\t", result.Values);
        }

        return values;
    }

    private string Error(string input) => string.Join("\n", _session.Evaluate(input).Errors);

    [Theory]
    [InlineData("local level: Level = High return level, level == High", "2\ttrue")]
    [InlineData("local level: Level = High level = Low return level", "1")]
    [InlineData("match Level.High case Low then \"low\" case High then \"high\" end", "high")]
    [InlineData("local function name(level: Level): string return match level case Low then \"low\" case High then \"high\" end end return name(High)", "high")]
    [InlineData("local task: { level: Level } = { level = High } return task.level", "2")]
    [InlineData("local function pick(): Level return High end return pick()", "2")]
    [InlineData("local levels: Level[] = { Low, High } return levels[1]", "2")]
    public void AMemberStandsForTheEnumOfAnEarlierInput(string input, string expected)
    {
        Assert.Equal(expected, Values("enum Level Low = 1 High end", input));
    }

    [Theory]
    [InlineData("enum Level Low = 1 High end local level: Level = High found = level == High and level", "2")]
    [InlineData("enum Level Low = 1 High end found = match Level.High case Low then \"low\" case High then \"high\" end", "high")]
    public void AMemberStandsForAnEnumOfItsOwnInput(string input, string expected) => Assert.Equal(expected, Values(input, "found"));

    [Fact]
    public void AGlobalOfTheSessionWinsOverAMember()
    {
        Values("enum Level Low = 1 High end", "Low = 7");

        Assert.Equal("7", Values("local level: Level = Low return level"));
        Assert.Equal("5", Values("local function set() High = 5 end set() local level: Level = High return level"));
        Assert.Equal("1", Values("Low = nil", "local level: Level = Low return level"));
    }

    [Fact]
    public void AnEarlierInputKeepsWhatItsNamesMeant()
    {
        Values("enum Level Low = 1 High end",
            "class Task level: Level = High function name(): string return match self.level case Low then \"low\" case High then \"high\" end end end",
            "High = 5 Low = 6");

        Assert.Equal("high\t2", Values("new Task():name(), new Task().level"));
    }

    [Fact]
    public void AnUnknownNameIsAGlobalWithoutAValue()
    {
        Assert.Equal("", Values("enum Level Low = 1 High end", "missing"));
        Assert.Equal("nil\t5", Values("function read() return later end", "before = read()", "later = 5", "before, read()"));
    }

    [Fact]
    public void AGlobalIsNarrowedByATest()
    {
        Values("extend string function shout(): string return self .. \"!\" end end", "word = \"hey\"");

        Assert.Equal("hey!", Values("(type(word) == \"string\" and word:shout() or \"\")"));
    }

    [Fact]
    public void ALoadedFileMatchesOnItsEnum()
    {
        var path = Path.Combine(_root, "levels.neb");
        File.WriteAllText(path, "enum Level\n    Low\n    High\nend\n\nfunction name(level: Level): string\n    return match level\n        case Low then \"low\"\n        case High then \"high\"\n    end\nend\n\nfound = name(High)\n");

        Assert.Empty(_session.Load(path).Errors);
        Assert.Equal("high\tlow", Values("found, name(Level.Low)"));
    }

    [Theory]
    [InlineData("class Tool static function make() return self end end", "E2013")]
    [InlineData("class Tool size: number = self.width end", "E2013")]
    [InlineData("interface Tool extends Missing end", "E1002")]
    [InlineData("class Tool extends Missing end", "E1002")]
    [InlineData("class Tool implements Missing end", "E1002")]
    [InlineData("new Missing()", "E1002")]
    public void AMistakeOfAFileIsOneHere(string input, string code) => Assert.Contains(code, Error(input));

    [Fact]
    public void ADeclarationIsWrittenWithTypesOfTheSession()
    {
        Values("enum Level Low = 1 High end", "declare current: Level", "current = Level.High");

        Assert.Equal("true\tfalse", Values("current == High, current == Low"));
        Assert.Contains("E2001", Error("local text: string = current"));
    }

    [Fact]
    public void ADeclarationIsForgottenWithTheTypesItIsWrittenWith()
    {
        Values("class Level end declare class Tool level: Level end declare tools: Tool[]", "function Level() return 3 end");

        Assert.Equal("3", Values("Level()"));
        Assert.Equal("", Values("local text: string = tools"));
    }

    [Fact]
    public void EveryOverloadOfADeclarationPersists()
    {
        Values("rawset(_G, \"half\", function(value) return value end)",
            "declare function half(value: number): number declare function half(value: string): string");

        Assert.Equal("1\ta", Values("local number: number = half(1) local text: string = half(\"a\") return number, text"));
    }
}
