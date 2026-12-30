using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>
/// The members of an enum come first wherever a value of it is written, however far the statement
/// around the cursor is. The cursor is the last <c>|</c> of each piece of code.
/// </summary>
public sealed class ExpectedEnumCompletionTests
{
    private const string Declarations =
        """
        enum Color
            Red
            Green
        end
        enum Size
            Small
            Large
        end
        interface Part
            color: Color
            size: Size?
        end
        class Pen
            color: Color = Color.Red
            other: Color?
            colors: Color[] = {}
            map: { [string]: Color } = {}
            function set(color: Color): nil print(color) end
            function pick(size: Size, color: Color): Color return color end
            BODY
        end
        local function paint(color: Color, size: Size?): nil print(color, size) end
        local function chooser(pick: (Color) -> nil) pick(Color.Red) end
        local pen = new Pen()
        local part: Part = { color = Color.Red }
        local mut current: Color = Color.Red
        local mut maybe: Color? = nil
        local list: Color[] = {}
        local map: { [string]: Color } = {}
        local keyed: { [Color]: number } = {}
        local function nested(): { inner: Part } return { inner = part } end
        """;

    /// <summary>Statements written behind the declarations.</summary>
    private static readonly string[] Statements =
    [
        "current = |",
        "pen.color = |",
        "nested().inner.color = |",
        "part.color = |",
        "list[1] = |",
        "map[\"a\"] = |",
        "map.a = |",
        "current, pen.color = Color.Red, |",
        "local x: Color = |",
        "local x: Color? = |",
        "local x: Size, y: Color = Size.Small, |",
        "local mut x: Color = |",
        "if current == |",
        "if current == | then print(1) end",
        "print(current ~= |)",
        "print(| == current)",
        "if pen.color == |",
        "if pen:pick(Size.Small, current) == |",
        "if maybe ~= nil and maybe == |",
        "if list[1] == |",
        "while current ~= |",
        "paint(|",
        "paint(|)",
        "paint(Color.Red, |",
        "pen:set(|)",
        "pen:pick(Size.Small, |)",
        "paint(R|)",
        "paint(Re|",
        "local p: Part = { color = | }",
        "local p: Part = { color = |",
        "local p: Part = {\n    color = |\n}",
        "local function f(p: Part) print(p) end\nf({ color = | })",
        "local p: Part = { color = Color.Red, size = | }",
        "local l: Color[] = { | }",
        "local l: Color[] = { Color.Red, | }",
        "local l: Color[] = {\n    Color.Red,\n    |\n}",
        "local m: { [string]: Color } = { a = | }",
        "local m: { [string]: Color } = { [\"a\"] = | }",
        "local m: { [Color]: number } = { [|] = 1 }",
        "print(keyed[|])",
        "current = maybe ?? |",
        "local x: Color = maybe ?? |",
        "paint(maybe ?? |)",
        "local x = maybe ?? |",
        "local x: Color = maybe or |",
        "local x: Color = pen ~= nil and | or Color.Red",
        "local x: Color = pen ~= nil and Color.Red or |",
        "current = (|)",
        "match current\n    case |\nend",
        "match current\n    case | then print(1)\nend",
        "match current\n    case Color.Red then print(1)\n    case |\nend",
        "match current\n    case |",
        "match pen.color\n    case | then print(1)\nend",
        "match pen:pick(Size.Small, current)\n    case | then print(1)\nend",
        "local n = match current case | then 1 case _ then 2 end",
        "local n: Color = match 1 case 1 then | case _ then Color.Red end",
        "local function f(c: Color = |) print(c) end",
        "local function f(c: Color = |",
        "local function f(a: number, c: Color = |) print(c) end",
        "local function f(): Color\n    return |\nend",
        "local function f(): (Size, Color)\n    return Size.Small, |\nend",
        "local function f(): Color\n    if pen then\n        return |\n    end\n    return Color.Red\nend",
        "local f: () -> Color = function() return | end",
        "local f = function(): Color return | end",
        "local function f(): Color\n    return match 1 case _ then | end\nend",
        "class Q\n    constructor(c: Color) print(c) end\nend\nlocal q = new Q(|)",
        "local x = | as Color",
        "guard current == |",
        "guard current == | else nil",
        "local function f(): Color\n    guard pen ~= nil else |\n    return Color.Red\nend",
        "local function o(c: Color, n: number): nil print(c, n) end\nlocal function o(c: Color, n: string, m: string): nil print(c, n, m) end\no(|",
        "local function o(n: number, c: Color): nil print(c, n) end\nlocal function o(n: string, c: Size): nil print(c, n) end\no(1, |)",
        "current = | -- which one",
        "current =|",
        "current =\n    |",
        "paint(\n    |\n)",
        "paint(\n    |",
        "print(pen:pick(Size.Small, |))",
        "print(pen:pick(Size.Small, |",
        "local function f()\n    pen.color = |\nend",
        "local function f()\n    if pen.color == |\nend",
        "local function f()\n    if pen.color == |\n        print(1)\n    end\nend",
        "for i = 1, 2 do\n    pen.color = |\nend",
        "chooser(function(c) pen.color = | end)",
        "chooser(function(c)\n    pen.color = |",
        "local function same<T>(a: T, b: T): T print(b) return a end\nlocal x: Color = same(|, current)",
        "class Holder<T>\n    value: T\n    constructor(value: T) self.value = value end\nend\nlocal h = new Holder(Color.Red)\nh.value = |",
        "local x: Color = pen ~= nil and pen:pick(Size.Small, |) or Color.Red",
        "chooser(function(c) print(c == |) end)",
        "if pen == nil then print(1)\nelseif current == |",
        "repeat print(1) until current == |",
        "print(tostring(current == |))",
        "part = { color = | }",
    ];

    /// <summary>Members written into the class <c>Pen</c>.</summary>
    private static readonly string[] Members =
    [
        "function m(): nil\n        self.color = |\n    end",
        "function m(): nil\n        self.color = G|\n    end",
        "function m(): nil\n        if self.color == |\n    end",
        "function m(): nil\n        if self.color == | then print(1) end\n    end",
        "function m(): nil\n        self:set(|)\n    end",
        "function m(): nil\n        self.colors = { | }\n    end",
        "function m(): nil\n        self.colors[1] = |\n    end",
        "function m(): nil\n        self.map = { a = | }\n    end",
        "function m(): nil\n        self.color = self.other ?? |\n    end",
        "function m(): Color\n        return |\n    end",
        "function m(c: Color = |): nil print(c) end",
        "constructor()\n        self.color = |\n    end",
        "constructor(c: Color = |) self.color = c end",
        "mine: Color = |",
        "mine: Color[] = { | }",
        "get mine(): Color return | end",
        "function m(): nil\n        match self.color\n            case |\n        end\n    end",
        "static function m(): Color return | end",
    ];

    [Fact]
    public Task InStatements() => OffersTheMembersFirstAsync(Statements.Select(statement => Declarations.Replace("BODY", "") + "\n" + statement + "\nprint(\"after\", part)\n"));

    [Fact]
    public Task InMembersOfAClass() => OffersTheMembersFirstAsync(Members.Select(member => Declarations.Replace("BODY", member) + "\n"));

    private static async Task OffersTheMembersFirstAsync(IEnumerable<string> programs)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", Declarations.Replace("BODY", "") + "\n"));
        await session.OpenAsync("src/main.neb");

        var missing = new List<string>();
        var version = 1;
        foreach (var program in programs)
        {
            var cursor = program.LastIndexOf('|');
            session.SendChange("src/main.neb", program[..cursor] + "{|cursor|}" + program[(cursor + 1)..], ++version);
            var first = (await session.CompletionItemsAsync("cursor")).OrderBy(item => item.SortText ?? item.Label, StringComparer.Ordinal).Take(2).Select(item => item.Label).ToList();
            if (first is not (["Red", "Green"] or ["Small", "Large"])) missing.Add($"{program[Math.Max(0, cursor - 60)..Math.Min(program.Length, cursor + 20)]} -> {string.Join(", ", first)}");
        }

        Assert.Empty(missing);
    }
}
