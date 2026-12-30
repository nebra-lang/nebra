using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>The tags of documentation comments follow a rename of what they describe.</summary>
public sealed class RenameDocumentationTests
{
    private const string Program = """
        --- Adds, with left before right.
        --- @param left number the left one, see left
        --- @param right number
        local function add({|parameter|}left: number, right: number): number
            return left + right
        end
        print(add(1, 2))

        --- Holds things.
        --- @generic T what it holds
        --- @field value T
        export class Box<{|type|}T>
            --- the thing
            {|field|}value: T

            --- Makes one.
            --- @param value T it
            constructor({|constructor|}value: T)
                self.value = value
            end

            --[[
             * Maps.
             * @generic K: string, U the result
             * @param map (T) -> U
             * @param key? K
             ]]
            function map<K extends string, {|result|}U>(map: (T) -> U, {|key|}key: K?): U
                print(key)
                return map(self.value)
            end
        end

        --- @param first string
        --- ```lua
        --- --- @param first no
        --- ```
        --- @param rest string
        function join({|first|}first: string, ...rest: string): string
            print(rest)
            return first
        end

        --- @param inner number
        local anonymous = function({|inner|}inner: number) print(inner) end
        anonymous(1)
        print(join("a"))

        """;

    [Theory]
    [InlineData("parameter", "--- @param renamed number the left one, see left")]
    [InlineData("constructor", "    --- @param renamed T it")]
    [InlineData("field", "--- @field renamed T")]
    [InlineData("key", "     * @param renamed? K")]
    [InlineData("first", "--- @param renamed string")]
    [InlineData("inner", "--- @param renamed number")]
    [InlineData("type", "--- @generic renamed what it holds|--- @field value renamed|    --- @param value renamed it|     * @param map (renamed) -> U")]
    [InlineData("result", "     * @generic K: string, renamed the result|     * @param map (T) -> renamed")]
    public async Task TheTagsThatDescribeANameFollowIt(string marker, string changed)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", Program));
        Assert.Empty(await session.OpenAsync("src/main.neb"));

        var renamed = session.Apply(await session.RenameEditAsync(marker, "renamed"))["src/main.neb"].Split('\n');

        var original = MarkedSource.Parse(Program).Text.Split('\n');
        var comments = Enumerable.Range(0, original.Length).Where(line => renamed[line] != original[line] && original[line].TrimStart() is ['-' or '*', ..]);
        Assert.Equal(changed.Split('|'), comments.Select(line => renamed[line]));
    }

    [Fact]
    public async Task TheCommentsOfInterfacesAndExtensionsFollowAsWell()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "interface Shape\n    --- @param factor number how much\n    function scale({|cursor|}factor: number): nil\nend\n\nextend string\n    --- @param times number\n    function again({|times|}times: number): string\n        return self:rep(times)\n    end\nend\nprint((\"a\"):again(2))\n"));
        Assert.Empty(await session.OpenAsync("src/main.neb"));

        Assert.Contains("@param by number how much", session.Apply(await session.RenameEditAsync("cursor", "by"))["src/main.neb"]);
        Assert.Contains("@param count number", session.Apply(await session.RenameEditAsync("times", "count"))["src/main.neb"]);
    }
}
