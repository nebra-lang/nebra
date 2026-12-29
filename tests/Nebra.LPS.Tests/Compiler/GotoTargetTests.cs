using Nebra.Configuration;
using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

public sealed class GotoTargetTests
{
    private const string Source = "local count = 0\n::again::\ncount = count + 1\nif count < 3 then\n    goto again\nend\nprint(count)\n";

    [Fact]
    public void GotoIsReportedOnATargetWithoutIt()
    {
        var build = ProjectBuild.Run(config => config.Target = LuaVersion.Lua51, ("src/main.neb", Source));

        Assert.Equal([DiagnosticCode.ErrGotoUnsupported], build.Errors.Select(error => error.Code));
    }

    [Theory]
    [InlineData(LuaVersion.Lua52)]
    [InlineData(LuaVersion.Lua54)]
    [InlineData(LuaVersion.LuaJIT)]
    public void GotoIsEmittedWhereTheTargetHasIt(LuaVersion target)
    {
        var build = ProjectBuild.Run(config => config.Target = target, ("src/main.neb", Source));

        Assert.Empty(build.Errors);
        Assert.Contains("goto again", build.Lua("src/main.neb"));
    }
}
