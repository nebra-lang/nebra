using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary><c>self</c> is only a keyword to methods; anything else may be named that, as in constructors of plain Lua.</summary>
public sealed class VariableNamedSelfTests
{
    [Theory]
    [InlineData("local Account = {}\nfunction Account.new()\n    local {|declared|}self = setmetatable({}, Account)\n    {|used|}self.balance = 0\n    return self\nend\n")]
    [InlineData("function {|declared|}self() end\n{|used|}self()\n")]
    [InlineData("local function {|declared|}self() end\n{|used|}self()\n")]
    [InlineData("for _, {|declared|}self in ipairs({ 1 }) do print({|used|}self) end\n")]
    [InlineData("local function show({|declared|}self: number) print({|used|}self) end\nshow(1)\n")]
    public async Task ItsDeclarationIsFound(string code)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", code));
        await session.OpenAsync("src/main.neb");

        Assert.Equal(session.Location("declared"), Assert.Single(await session.DefinitionAsync("used")));
        Assert.Contains(session.Location("declared"), await session.ReferencesAsync("used", true));
        Assert.Contains(session.Location("used"), await session.ReferencesAsync("declared", false));
    }

    [Theory]
    [InlineData("class {|declared|}Account\n    balance: number = 0\n    function show() print({|used|}self.balance) end\nend\n")]
    [InlineData("local {|declared|}account = {}\nfunction account:show() print({|used|}self) end\n")]
    public async Task TheReceiverOfAMethodLeadsToWhatHasTheMethod(string code)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", code));
        await session.OpenAsync("src/main.neb");

        Assert.Equal(session.Location("declared"), Assert.Single(await session.DefinitionAsync("used")));
    }
}
