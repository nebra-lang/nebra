using Nebra.LPS.Tests.Harness;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Tests.Features;

/// <summary>Members that are neither plain fields nor plain methods, and names that belong to no value.</summary>
public sealed class MemberKindTests
{
    private const string Source = """
        extend string
            --- The first character.
            get {|getter|}first(): string
                return self:sub(1, 1)
            end

            operator {|extensionOperator|}*(times: number): string
                return self
            end
        end

        class {|class|}Money
            --- When.
            static {|staticField|}created: number = 0
            protected static {|hiddenField|}hidden: number = 0
            {|field|}amount: number = 0

            --- Adds.
            operator {|add|}+(other: Money): Money
                return self
            end

            operator {|index|}[](key: string): number
                return 1
            end

            operator {|length|}#(): number
                return 1
            end

            protected static function {|hiddenFunction|}secret(): nil
            end

            function peek(): number
                Money.secret()
                return Money.hidden
            end
        end

        local function {|sum|}sum(left: Money, right: Money): number
            local total = {|run|}left + right
            return total["a"] + #total
        end

        local function {|initial|}initial(text: string): string
            return (text * 2).{|getterUse|}first
        end

        print(sum(new Money(), new Money()), initial("abc"), Money.{|staticUse|}created)

        local function same<{|typeParameter|}T extends Money>(value: {|typeUse|}T): T
            return value
        end

        class Pair<{|classParameter|}K>
            item: {|classUse|}K?
        end

        print(same(new Money()), new Pair())
        """;

    private static async Task<LspSession> Start(string source = Source)
    {
        var session = await LspSession.StartAsync(("src/main.neb", source));
        Assert.DoesNotContain(await session.OpenAsync("src/main.neb"), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        return session;
    }

    [Theory]
    [InlineData("getter", "get string.first: string")]
    [InlineData("getterUse", "get string.first: string")]
    [InlineData("extensionOperator", "operator *(times: number): string")]
    [InlineData("add", "operator +(other: Money): Money")]
    [InlineData("index", "operator [](key: string): number")]
    [InlineData("length", "operator #(): number")]
    [InlineData("staticField", "(static field) Money.created: number")]
    [InlineData("staticUse", "(static field) Money.created: number")]
    [InlineData("hiddenField", "(protected static field) Money.hidden: number")]
    [InlineData("field", "(field) Money.amount: number")]
    [InlineData("typeParameter", "(type parameter) T extends Money")]
    [InlineData("typeUse", "(type parameter) T extends Money")]
    [InlineData("classParameter", "(type parameter) K")]
    [InlineData("classUse", "(type parameter) K")]
    public async Task TheHoverSaysWhatAMemberIs(string marker, string expected)
    {
        await using var session = await Start();

        Assert.Contains(expected, await session.HoverAsync(marker));
    }

    [Fact]
    public async Task TheHoverOfAGetterAndAnOperatorShowsTheirComment()
    {
        await using var session = await Start();

        Assert.Contains("The first character.", await session.HoverAsync("getter"));
        Assert.Contains("The first character.", await session.HoverAsync("getterUse"));
        Assert.Contains("Adds.", await session.HoverAsync("add"));
    }

    [Fact]
    public async Task TheBodyOfAClassUsesNoInternalNames()
    {
        await using var session = await Start();

        var hover = await session.HoverAsync("class");

        Assert.Contains("static created: number", hover);
        Assert.Contains("operator +(other: Money): Money", hover);
        Assert.Contains("operator [](key: string): number", hover);
        Assert.Contains("operator #(): number", hover);
        Assert.DoesNotContain("__", hover);
    }

    [Theory]
    [InlineData("typeUse", "typeParameter")]
    [InlineData("classUse", "classParameter")]
    [InlineData("getterUse", "getter")]
    public async Task TheDefinitionIsFound(string marker, string declaration)
    {
        await using var session = await Start();

        Assert.Equal([session.Location(declaration)], await session.DefinitionAsync(marker));
    }

    [Fact]
    public async Task TheOutlineListsGettersAndOperatorsOfAnExtension()
    {
        await using var session = await Start();

        var extension = (await session.DocumentSymbolsAsync("src/main.neb")).Single(symbol => symbol.Name.StartsWith("extend"));

        Assert.Equal([("get first", SymbolKind.Property), ("operator *", SymbolKind.Operator)], extension.Children!.Select(member => (member.Name, member.Kind)));
    }

    [Theory]
    [InlineData("add", "operator +", "sum")]
    [InlineData("index", "operator []", "sum")]
    [InlineData("length", "operator #", "sum")]
    [InlineData("extensionOperator", "operator *", "initial")]
    [InlineData("getter", "first", "initial")]
    public async Task TheCallHierarchyKnowsWhoRunsAnOperatorOrGetter(string marker, string name, string caller)
    {
        await using var session = await Start();

        var item = await session.PrepareCallHierarchyAsync(marker);
        Assert.Equal(name, item!.Name);
        Assert.Equal([caller], (await session.IncomingCallsAsync(item)).Select(call => call.Caller));
    }

    [Fact]
    public async Task TheCallHierarchyListsTheOperatorsAFunctionRuns()
    {
        await using var session = await Start();

        var item = await session.PrepareCallHierarchyAsync("sum");

        Assert.Equal(["operator #", "operator +", "operator []"], (await session.OutgoingCallsAsync(item!)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AParameterWithoutANameGetsNone()
    {
        await using var session = await Start("""
            local {|run|}run: (string) -> number = function(text: string): number
                return #text
            end
            print({|call|}run({|argument|}"a"))
            local mixed: (string, count: number) -> nil = function(text, count)
            end
            mixed("a", {|named|}1)
            """);

        Assert.Contains("(string) -> number", await session.HoverAsync("run"));
        Assert.DoesNotContain("arg0", await session.HoverAsync("call"));
        Assert.Equal([(session.Location("named"), "count:")], await session.InlayHintsAsync("src/main.neb"));
        Assert.DoesNotContain("arg0", (await session.SignatureHelpAsync("argument"))!.Signatures.Single().Label);
    }

    [Fact]
    public async Task ALabelIsKnownFromBothOfItsPlaces()
    {
        await using var session = await Start("""
            for index = 1, 3 do
                if index == 2 then goto {|goto|}skip end
                print(index)
                ::{|label|}skip::
            end
            """);

        Assert.Contains("(label) skip", await session.HoverAsync("goto"));
        Assert.Contains("(label) skip", await session.HoverAsync("label"));
        Assert.Equal([session.Location("label")], await session.DefinitionAsync("goto"));
        Assert.Equal([session.Location("goto"), session.Location("label")], await session.RenameAsync("goto", "next_one"));
    }
}
