using Nebra.Doc;

namespace Nebra.LPS.Tests.Tooling;

public sealed class DocCommentParserTests
{
    private static readonly HashSet<string> KnownTypes = ["Point", "T"];

    private static DocComment Parse(params string[] lines) => DocCommentParser.Parse(lines, KnownTypes);

    [Theory]
    [InlineData("a The first", null, "The first")]
    [InlineData("a first", null, "first")]
    [InlineData("a Really? Yes", null, "Really? Yes")]
    [InlineData("a (optional) The first", null, "(optional) The first")]
    [InlineData("a e.g. the first", null, "e.g. the first")]
    [InlineData("a Note: the first", null, "Note: the first")]
    [InlineData("a number The first", "number", "The first")]
    [InlineData("a Point The first", "Point", "The first")]
    [InlineData("a T", "T", "")]
    [InlineData("a string? The first", "string?", "The first")]
    [InlineData("a Player", "Player", "")]
    [InlineData("a Player # who", "Player", "who")]
    [InlineData("a Player - who", "Player", "who")]
    [InlineData("a - who", null, "who")]
    [InlineData("a string[] names", "string[]", "names")]
    [InlineData("a string | nil the name", "string | nil", "the name")]
    [InlineData("a string|number the name", "string|number", "the name")]
    [InlineData("a \"on\"|\"off\" the state", "\"on\"|\"off\"", "the state")]
    [InlineData("a fun(a: number, b?: string): string text", "fun(a: number, b?: string): string", "text")]
    [InlineData("a fun() text", "fun()", "text")]
    [InlineData("a (a: number) -> nil text", "(a: number) -> nil", "text")]
    [InlineData("a table<string, number> text", "table<string, number>", "text")]
    [InlineData("a { x: number, y: number } text", "{ x: number, y: number }", "text")]
    [InlineData("a api.Player text", "api.Player", "text")]
    [InlineData("a keyof Point text", "keyof Point", "text")]
    [InlineData("a Point[\"x\"] text", "Point[\"x\"]", "text")]
    public void TheTypeOfAParameterIsToldFromItsText(string tag, string? type, string description)
    {
        var parameter = Assert.Single(Parse("@param " + tag).Params);

        Assert.Equal("a", parameter.Name);
        Assert.Equal(type, parameter.TypeText);
        Assert.Equal(description, parameter.Description);
    }

    [Theory]
    [InlineData("The sum", null, null, "The sum")]
    [InlineData("true when it is there", null, null, "true when it is there")]
    [InlineData("number", "number", null, "")]
    [InlineData("number The sum", "number", null, "The sum")]
    [InlineData("number sum # The sum", "number", "sum", "The sum")]
    [InlineData("number # The sum", "number", null, "The sum")]
    public void TheTypeOfAReturnValueIsToldFromItsText(string tag, string? type, string? name, string description)
    {
        var returned = Assert.Single(Parse("@return " + tag).Returns);

        Assert.Equal((type, name, description), (returned.TypeText, returned.Name, returned.Description));
    }

    [Fact]
    public void TheTextKeepsItsLinesAndItsMarkdown()
    {
        var doc = Parse("# Title", "", "- one", "- two", "  more", "", "```lua", "@side(server)", "", "local x = 1", "```");

        Assert.Equal("# Title", doc.Summary);
        Assert.Equal("Title", doc.Headline);
        Assert.Equal("- one\n- two\n  more\n\n```lua\n@side(server)\n\nlocal x = 1\n```", doc.Remarks);
        Assert.Empty(doc.Custom);
    }

    [Fact]
    public void ATagGoesOnUntilAnEmptyLine()
    {
        var doc = Parse("Summary", "@param a number The first,", "  which goes on", "@return The sum", "of both", "", "Remarks");

        Assert.Equal("The first,\nwhich goes on", doc.Params[0].Description);
        Assert.Equal("The sum\nof both", doc.Returns[0].Description);
        Assert.Equal("Summary", doc.Summary);
        Assert.Equal("Remarks", doc.Remarks);
    }

    [Fact]
    public void AnExampleGoesOnUntilTheNextTag()
    {
        var doc = Parse("@example", "  local a = 1", "", "  print(a)", "@since 1.0");

        Assert.Equal("local a = 1\n\nprint(a)", Assert.Single(doc.Examples));
        Assert.Equal("1.0", doc.Since);
    }

    [Fact]
    public void EveryTagIsKept()
    {
        var doc = Parse("@throws When a is nil", "@throws When b is nil", "@field x number The x", "@field private y? string",
            "@generic T the thing", "@generic K: string, V", "@author Someone", "@todo", "@async", "text after a flag");

        Assert.Equal(["When a is nil", "When b is nil"], doc.Throws);
        Assert.Equal([("x", "number", "The x"), ("y", "string", "")], doc.Fields.Select(field => (field.Name, field.TypeText!, field.Description)));
        Assert.Equal([("T", null, "the thing"), ("K", "string", ""), ("V", null, "")], doc.Generics.Select(generic => (generic.Name, generic.Bound, generic.Description)));
        Assert.Equal(["Someone"], doc.Custom["author"]);
        Assert.Equal([""], doc.Custom["todo"]);
        Assert.True(doc.Async);
        Assert.Equal("text after a flag", doc.Summary);
    }

    [Theory]
    [InlineData("--- text\nlocal x = 1", "text")]
    [InlineData("--- text\n@side(server)\nlocal x = 1", "text")]
    [InlineData("--[[ text ]]\nlocal x = 1", "text")]
    [InlineData("--[[\n  text\n    more\n]]\nlocal x = 1", "text\n  more")]
    [InlineData("--[[\n * text\n * **more**\n]]\nlocal x = 1", "text\n**more**")]
    [InlineData("--[[\n**text**\n]]\nlocal x = 1", "**text**")]
    [InlineData("--- text\n\nlocal x = 1", null)]
    [InlineData("-- text\nlocal x = 1", null)]
    [InlineData("--------\nlocal x = 1", null)]
    [InlineData("--------\n-- text\n--------\nlocal x = 1", null)]
    [InlineData("--[[ a ]]\nlocal t = t[t[1]]\nlocal x = 1", null)]
    [InlineData("local s = [[ text ]]\nlocal x = 1", null)]
    public void OnlyACommentDirectlyAboveADeclarationDocumentsIt(string source, string? summary)
    {
        Assert.Equal(summary, DocCommentParser.ExtractAt(source, source.Split('\n').Length)?.Summary);
    }
}
