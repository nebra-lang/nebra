using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The messages for a function held by a field that is called like a method.</summary>
public sealed class HeldFunctionMessageTests
{
    private const string Button = """
        class Button
            onClick: (number) -> nil = function(count) end
            get handler(): (number) -> nil return function(count) end end
        end

        """;

    private static Diagnostic Only(string source) => Assert.Single(ProjectBuild.Run(null, ("src/main.neb", Button + source)).Compiler.Diagnostics.Diagnostics);

    [Theory]
    [InlineData("local button = new Button()\nbutton:onClick(1)\n", "onClick")]
    [InlineData("local button = new Button()\nbutton:handler(1)\n", "handler")]
    [InlineData("local function press(button: Button | Button?) button:onClick(1) end\n", "onClick")]
    public void AFunctionWithoutAPlaceForTheObjectIsCalledWithADot(string source, string name)
    {
        var warning = Only(source);

        Assert.Equal(DiagnosticCode.WarnColonCallWithoutSelf, warning.Code);
        Assert.Equal($"'{name}' is called with ':' but declares no 'self' parameter; the receiver is passed as its first argument", warning.Message);
        Assert.Equal("call it with '.' instead, or give it an explicit 'self' first parameter", warning.Help);
    }

    [Theory]
    [InlineData("onClick", "field")]
    [InlineData("handler", "getter")]
    public void SuperReachesMethodsOnly(string name, string kind)
    {
        var error = Only($"class Special extends Button\n    function press()\n        super:{name}(1)\n    end\nend\n");

        Assert.Equal(DiagnosticCode.ErrNoSuchMethod, error.Code);
        Assert.Equal($"type 'Button' has no method '{name}'", error.Message);
        Assert.Equal($"'{name}' is a {kind}; call the function it holds with 'self.{name}(...)'", error.Help);
    }
}
