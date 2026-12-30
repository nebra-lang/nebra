using Nebra.Configuration;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Which names <c>[mangle]</c> shortens and to what; that programs still work is covered by <c>test/programs</c>.</summary>
public sealed class MangleTests
{
    private const string Program = """
        local limit = 10

        local function add(first: number, second: number): number
            local total = first + second
            for index = 1, 3 do total = total + index end
            return total
        end

        function shared(value: number): number return value end

        print(add(limit, 2), shared(1))
        """;

    private static string Lua(Action<Config> configure, string source = Program)
    {
        return ProjectBuild.Run(config =>
        {
            config.Reflection.Mode = ReflectionMode.None;
            configure(config);
        }, ("src/main.neb", source)).Lua("src/main.neb").ReplaceLineEndings("\n");
    }

    private static string Mangled(Action<MangleSection> configure, string source = Program)
    {
        return Lua(config =>
        {
            config.Mangle.Enabled = true;
            configure(config.Mangle);
        }, source);
    }

    [Fact]
    public void LocalsAndParametersAreCountedThroughInTheOrderOfTheirDeclaration()
    {
        Assert.Equal("""
            local limit = 10
            local function add(a, b)
            	local c = a + b
            	for d = 1, 3 do
            		c = c + d
            	end
            	return c
            end
            function shared(e)
            	return e
            end
            print(add(limit, 2), shared(1))

            """.ReplaceLineEndings("\n"), Mangled(_ => { }));
    }

    [Fact]
    public void TopLevelNamesAndFunctionsFollowTheirSettings()
    {
        var lua = Mangled(mangle => (mangle.MangleTopLevel, mangle.KeepFunctionNames) = (true, false));

        Assert.StartsWith("local a = 10\nlocal function b(c, d)\n", lua);
        Assert.Contains("function shared(g)", lua);
        Assert.Contains("print(b(a, 2), shared(1))", lua);
    }

    [Fact]
    public void ParametersCanKeepTheirNames()
    {
        var lua = Mangled(mangle => mangle.MangleParams = false);

        Assert.Contains("local function add(first, second)", lua);
        Assert.Contains("local a = first + second", lua);
        Assert.Contains("for b = 1, 3 do", lua);
    }

    [Fact]
    public void LocalsCanKeepTheirNames()
    {
        var lua = Mangled(mangle => mangle.MangleLocals = false);

        Assert.Contains("local function add(a, b)", lua);
        Assert.Contains("local total = a + b", lua);
        Assert.Contains("for index = 1, 3 do", lua);
    }

    [Fact]
    public void ANameTheFileUsesIsNotGivenToSomethingElse()
    {
        var lua = Mangled(_ => { }, "local a = 1\nlocal function read(value: number): number return value + a end\nprint(read(1))\n");

        Assert.Contains("local function read(b)", lua);
    }

    [Fact]
    public void ManyNamesAreNeitherKeywordsNorTheSame()
    {
        var names = Enumerable.Range(0, 4000).Select(index => $"variable{index}").ToList();
        var source = string.Join("\n", names.Chunk(100).Select(chunk => "do\n" + string.Join("\n", chunk.Select(name => $"local {name} = 1\nprint({name})")) + "\nend"));

        var lua = Mangled(_ => { }, source);
        var given = lua.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("local ")).Select(line => line.Split(' ')[1]).ToList();

        Assert.Equal(names.Count, given.Distinct().Count());
        Assert.All(given, name => Assert.InRange(name.Length, 1, 3));
        Assert.DoesNotContain(given, name => name is "do" or "if" or "in" or "or" or "and" or "end" or "for" or "nil" or "not");
    }

    [Fact]
    public void MinifyingAloneKeepsNames() => Assert.Contains("local function add(first,second)", Lua(config => config.Minify = true).Replace(", ", ","));
}
