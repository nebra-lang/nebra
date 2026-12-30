using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>"Organize imports" removes only what the file does not use and leaves everything else on the lines alone.</summary>
public sealed class OrganizeImportsBehaviourTests
{
    private static readonly (string Path, string Text)[] Files =
    [
        ("src/lib.neb",
            "export class Square\n    side: number = 1\nend\n" +
            "export enum Color\n    Red\n    Blue\nend\n" +
            "export interface Shape\n    side: number\nend\n" +
            "export function greet(): string return \"hi\" end\n" +
            "export function farewell(): string return \"bye\" end\n" +
            "export async function later(): number return 7 end\n"),
        ("src/util.neb", "export local version: number = 1\n"),
        ("src/extra.neb", "export extend string\n    function shout(): string return self .. \"!\" end\nend\nexport local extra: number = 1\n"),
        ("src/loud.neb", "print(\"loud\")\nexport local loud: number = 1\n"),
        ("src/angry.neb", "print(\"angry\")\nexport local angry: number = 1\n"),
        ("src/behind.neb", "import { loud } from \"loud\"\nexport local behind: number = loud\n")
    ];

    [Theory]
    [InlineData("local x: any = nil\nprint(x is Square)\n", "Square")]
    [InlineData("local x: any = 5\nlocal y = x as Square?\nprint(y)\n", "Square")]
    [InlineData("local f = function(s: Shape?): Shape? return s end\nprint(f(nil))\n", "Shape")]
    [InlineData("extend Square\n    function double(): number return self.side * 2 end\nend\nprint(1)\n", "Square")]
    [InlineData("local c: any = 1\nprint(match c case 1 then greet() case _ then \"none\" end)\n", "greet")]
    [InlineData("async function run(): nil\n    print(await later())\nend\nrun()\n", "later")]
    [InlineData("local list: { [string]: Square[] } = {}\nprint(#list)\n", "Square")]
    [InlineData("local s = `{greet()}`\nprint(s)\n", "greet")]
    [InlineData("local c: Color = Red\nprint(c == Color.Red)\n", "Color")]
    [InlineData("class Cube extends Square end\nprint(new Cube().side)\n", "Square")]
    [InlineData("local function first<T extends Shape>(v: T): T return v end\nprint(first ~= nil)\n", "Shape")]
    public async Task ANameThatIsUsedStays(string rest, string name)
    {
        var source = "{|cursor|}import { farewell, " + name + " } from \"lib\"\n\n" + rest;

        Assert.Equal("import { " + name + " } from \"lib\"\n\n" + rest, await Organized(source));
    }

    [Theory]
    [InlineData("{|cursor|}import { greet, farewell } from \"lib\" print(\"kept\")\nprint(greet())\n",
        "import { greet } from \"lib\" print(\"kept\")\nprint(greet())\n")]
    [InlineData("{|cursor|}import { farewell } from \"lib\" print(\"kept\")\n", "print(\"kept\")\n")]
    [InlineData("print(\"first\") {|cursor|}import { farewell } from \"loud2\"\n", "print(\"first\") import \"loud2\"\n")]
    [InlineData("{|cursor|}import { greet, farewell } from \"lib\" -- the words\nprint(greet())\n",
        "import { greet } from \"lib\" -- the words\nprint(greet())\n")]
    [InlineData("{|cursor|}import { version } from \"util\"\n-- the words\nimport { greet, farewell } from \"lib\"\nprint(greet(), version)\n",
        "import { version } from \"util\"\n-- the words\nimport { greet } from \"lib\"\nprint(greet(), version)\n")]
    [InlineData("{|cursor|}import {\n    greet, -- hello\n    farewell -- goodbye\n} from \"lib\"\nprint(greet())\n", null)]
    [InlineData("{|cursor|}import { version } from \"util\"\nprint(version)\nimport { greet, farewell } from \"lib\"\nprint(greet())\n",
        "import { version } from \"util\"\nprint(version)\nimport { greet } from \"lib\"\nprint(greet())\n")]
    [InlineData("{|cursor|}import { version } from \"util\"\r\nimport { farewell, greet } from \"lib\"\r\n\r\nprint(greet(), version)\r\n",
        "import { greet } from \"lib\"\r\nimport { version } from \"util\"\r\n\r\nprint(greet(), version)\r\n")]
    [InlineData("{|cursor|}import {\n    farewell,\n    Square,\n    greet\n} from 'lib'\n\nprint(greet(), new Square().side)\n",
        "import {\n    Square,\n    greet\n} from 'lib'\n\nprint(greet(), new Square().side)\n")]
    [InlineData("{|cursor|}import { version } from \"util\"\n\n\nimport { greet } from \"lib\"\nprint(greet(), version)",
        "import { greet } from \"lib\"\nimport { version } from \"util\"\nprint(greet(), version)")]
    [InlineData("{|cursor|}import { farewell } from \"lib\"\n(print or error)(1)\n", null)]
    public async Task WhatElseIsOnTheLinesStays(string source, string? expected)
    {
        Assert.Equal(expected, await Organized(source));
    }

    [Theory]
    [InlineData("{|cursor|}import { loud } from \"loud\"\nprint(1)\n", "import \"loud\"\nprint(1)\n")]
    [InlineData("{|cursor|}import { behind } from \"behind\"\nprint(1)\n", "import \"behind\"\nprint(1)\n")]
    [InlineData("{|cursor|}import { extra } from \"extra\"\nprint((\"a\"):shout())\n", "import \"extra\"\nprint((\"a\"):shout())\n")]
    [InlineData("{|cursor|}import { loud } from \"loud\"\nimport { angry } from \"angry\"\nimport { greet } from \"lib\"\nprint(loud, angry, greet())\n",
        "import { loud } from \"loud\"\nimport { greet } from \"lib\"\nimport { angry } from \"angry\"\nprint(loud, angry, greet())\n")]
    [InlineData("{|cursor|}import { loud } from \"loud\"\nimport { angry } from \"angry\"\nprint(loud, angry)\n", null)]
    [InlineData("{|cursor|}import type { Shape } from \"lib\"\nimport { greet } from \"lib\"\nlocal s: Shape? = nil\nprint(s, greet())\n", null)]
    [InlineData("{|cursor|}import type { Shape, Square } from \"lib\"\nlocal s: Shape? = nil\nprint(s)\n", "import type { Shape } from \"lib\"\nlocal s: Shape? = nil\nprint(s)\n")]
    [InlineData("{|cursor|}import * as util from \"util\"\nimport { farewell, greet as hello } from \"lib\"\nprint(util.version, hello())\n",
        "import { greet as hello } from \"lib\"\nimport * as util from \"util\"\nprint(util.version, hello())\n")]
    [InlineData("{|cursor|}import { greet as hello } from \"lib\"\nlocal function f(hello: string): string return hello end\nprint(f(\"x\"))\n",
        "local function f(hello: string): string return hello end\nprint(f(\"x\"))\n")]
    public async Task ModulesStillRunInTheirOrder(string source, string? expected)
    {
        Assert.Equal(expected, await Organized(source));
    }

    private static Task<string?> Organized(string source)
    {
        return RefactoredProgram.ApplyAsync("Organize imports", source, source.Contains("loud2") ? [.. Files, ("src/loud2.neb", "print(1)\nexport local farewell: number = 1\n")] : Files);
    }
}
