using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>How a command uses the index of the registry when that cannot be loaded.</summary>
public sealed class RegistryIndexTests : IDisposable
{
    private readonly CommandLineWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public void AnOutdatedIndexIsMentionedOnce()
    {
        _workspace.Commit("github.com/own/lib", "v1.0.0", ("nebra.toml", "name = \"lib\"\n"), ("init.lua", "return 1\n"));
        _workspace.Commit("github.com/own/other", "v1.0.0", ("nebra.toml", "name = \"other\"\n"), ("init.lua", "return 2\n"));
        _workspace.WriteRegistry("""{ "@own/lib": "github:own/lib", "@own/other": "github:own/other" }""");
        File.SetLastWriteTimeUtc(_workspace.PathOf("home/cache/registry/index.json"), DateTime.UtcNow.AddDays(-3));
        _workspace.Write("app/nebra.toml", "name = \"app\"\n[dependencies]\n\"@own/lib\" = \"@own/lib\"\n\"@own/other\" = \"@own/other\"\n");
        _workspace.Write("missing/nebra.toml", "name = \"missing\"\n[dependencies]\n\"@own/nope\" = \"@own/nope\"\n");

        Assert.Equal(1, Warnings(_workspace.Succeed("app", "install").Errors));
        Assert.Equal(1, Warnings(_workspace.Fail("missing", "install").Errors));
    }

    private static int Warnings(string errors) => errors.Split("warning: registry refresh failed").Length - 1;
}
