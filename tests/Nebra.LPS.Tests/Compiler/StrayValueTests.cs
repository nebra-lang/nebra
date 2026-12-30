using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>
/// The parser finds a number or another value that is no statement only at the code after it. The
/// error is at the value nevertheless.
/// </summary>
public sealed class StrayValueTests
{
    private const string InFront = "a `,`, an `=` or an operator is missing in front of it";
    private const string Alone = "a value alone is not a statement; assign it to a variable or pass it to a function";
    private const string AloneOrCalled = "a value alone is not a statement; a call has parentheses";

    private static IReadOnlyList<Diagnostic> Errors(string source) => ProjectBuild.Run(null, ("src/main.neb", source)).Errors.ToList();

    [Theory]
    [InlineData("local x = 1.5.2\nprint(x)\n", 11, 16, "1.5.2")]
    [InlineData("local x = 127.0.0.1\nprint(x)\n", 11, 20, "127.0.0.1")]
    [InlineData("local x = 0x1.8.2\nprint(x)\n", 11, 18, "0x1.8.2")]
    [InlineData("local x = .5.5e3\nprint(x)\n", 11, 17, ".5.5e3")]
    [InlineData("local x = 1.5.2:foo()\nprint(x)\n", 11, 16, "1.5.2")]
    [InlineData("if 1.5.2 then end\n", 4, 9, "1.5.2")]
    [InlineData("return 1.5.2", 8, 13, "1.5.2")]
    [InlineData("local x = { 1.5, 1.5.2 }\nprint(x)\n", 18, 23, "1.5.2")]
    public void ANumberWithTwoDotsIsOneMalformedNumber(string source, int start, int end, string number)
    {
        var error = Assert.Single(Errors(source));

        Assert.Equal((DiagnosticCode.ErrUnexpectedToken, $"malformed number `{number}`"), (error.Code, error.Message));
        Assert.Equal((1, start, 1, end), (error.Span.StartLn, error.Span.StartCol, error.Span.EndLn, error.Span.EndCol));
    }

    [Theory]
    [InlineData("local a = {}\nlocal x = a.1\nprint(x)\n", 12, ".1", "an element is read with brackets: `[1]`")]
    [InlineData("local a = {}\na.1 = 5\nprint(a)\n", 2, ".1", "an element is read with brackets: `[1]`")]
    [InlineData("local a = {}\na[1].2()\nprint(a)\n", 5, ".2", "an element is read with brackets: `[2]`")]
    [InlineData("local a = 1\nlocal x = a 1\nprint(x)\n", 13, "1", InFront)]
    [InlineData("local a = 1\nlocal x = 1 2\nprint(a)\n", 13, "2", InFront)]
    [InlineData("local a = 1\nlocal x = 5 .5\nprint(a)\n", 13, ".5", InFront)]
    [InlineData("local a = 1\nlocal x = nil 5\nprint(a)\n", 15, "5", InFront)]
    [InlineData("local a = 1\nlocal x 5\nprint(a)\n", 9, "5", InFront)]
    [InlineData("local a = 1\nprint(a) 5\nprint(a)\n", 10, "5", InFront)]
    [InlineData("local a = 1\n5\nprint(a)\n", 1, "5", Alone)]
    [InlineData("local a = 1\n5.", 1, "5.", Alone)]
    [InlineData("local a = 1\n5 + 3\nprint(a)\n", 1, "5", Alone)]
    [InlineData("local a = 1\n1.hour\nprint(a)\n", 1, "1.hour", Alone)]
    [InlineData("local a = 1\na\nprint(a)\n", 1, "a", AloneOrCalled)]
    [InlineData("local a = 1\na.b\nprint(a)\n", 1, "a.b", AloneOrCalled)]
    [InlineData("local a = 1\na.b.c", 1, "a.b.c", AloneOrCalled)]
    [InlineData("local a = 1\na[1]\nprint(a)\n", 1, "a[1]", AloneOrCalled)]
    [InlineData("local a = 1\na.b:c\nprint(a)\n", 1, "a.b:c", AloneOrCalled)]
    [InlineData("local a = 1\nif a then a.b end\nprint(a)\n", 11, "a.b", AloneOrCalled)]
    [InlineData("local a = 1\n(a)\nprint(a)\n", 1, "(a)", Alone)]
    [InlineData("local a = 1\na.b, a.c\nprint(a)\n", 1, "a.b, a.c", Alone)]
    [InlineData("local a = 1\nnew Foo\nprint(a)\n", 1, "new Foo", AloneOrCalled)]
    [InlineData("local a = 1\nlocal x = 1 (2)\nprint(a)\n", 13, "(", InFront)]
    [InlineData("local a = 1\nlocal x = a.b a.c\nprint(a)\n", 15, "a", InFront)]
    public void AValueThatIsNoStatementIsReportedWhereItStands(string source, int column, string value, string help)
    {
        var error = Assert.Single(Errors(source));

        Assert.Equal((DiagnosticCode.ErrUnexpectedToken, $"unexpected `{value}`", help), (error.Code, error.Message, error.Help));
        Assert.Equal((2, column, 2, column + value.Length), (error.Span.StartLn, error.Span.StartCol, error.Span.EndLn, error.Span.EndCol));
    }

    [Fact]
    public void AMistakeInTheNextLineIsStillReported()
    {
        Assert.Equal(["1:13", "2:11", "4:1", "5:11"], Errors("local x = 1 2\nlocal y = = 3\nprint(x)\nx.y\nlocal z = = 4\n").Select(error => $"{error.Span.StartLn}:{error.Span.StartCol}"));
    }

    [Theory]
    [InlineData("local t = {}\nprint(t.)\n", "expected a name behind `.`")]
    [InlineData("local t = {}\nprint(t?.)\n", "expected a name behind `?.`")]
    [InlineData("local t = {}\nprint(t:)\n", "the code after `:` is missing")]
    [InlineData("local t = {}\nprint(t, )\n", "the code after `,` is missing")]
    [InlineData("local t = {}\nprint(new )\n", "the code after `new` is missing")]
    [InlineData("print(1)\ntry print(1) catch () print(2) end\n", "the code after `(` is missing")]
    [InlineData("print(1)\nlocal value: - | 0 = 5\n", "expected a number here")]
    public void WhatIsMissingInFrontOfABracketIsNamed(string source, string help)
    {
        var error = Assert.Single(Errors(source));

        Assert.Equal((DiagnosticCode.ErrUnexpectedToken, 2, help), (error.Code, error.Span.StartLn, error.Help));
    }
}
