using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>A global function can get any name no global has, whatever else the libraries use the name for.</summary>
public sealed class RenameGlobalTests
{
    private const string Main = "src/main.neb";
    private const string Greet = "function {|at|}greet(): string return \"hi\" end\nprint(greet())\n";

    private static readonly (string, string)[] Package =
    [
        ("nebra_modules/host/nebra.toml", "name = \"host\"\nversion = \"0.1.0\"\ntype = \"library\"\nsource = \".\"\n"),
        ("nebra_modules/host/init.d.neb", """
            declare function spawn(actor: string, place: number): number
            declare module "host"
                function connect(address: string): number
                port: number
            end
            """)
    ];

    [Theory]
    [InlineData("name")]
    [InlineData("text")]
    [InlineData("value")]
    [InlineData("message")]
    [InlineData("path")]
    [InlineData("list")]
    [InlineData("callback")]
    [InlineData("options")]
    [InlineData("i")]
    [InlineData("s")]
    [InlineData("upper")]
    [InlineData("actor")]
    [InlineData("address")]
    [InlineData("connect")]
    [InlineData("port")]
    [InlineData("hello")]
    public async Task ANameThatIsNoGlobal(string newName)
    {
        await using var session = await LspSession.StartAsync([(Main, Greet), .. Package]);
        await session.OpenAsync(Main);

        var changed = session.Apply(await session.RenameEditAsync("at", newName))[Main];
        Assert.Equal($"function {newName}(): string return \"hi\" end\nprint({newName}())\n", changed);
        Assert.Equal("hi", RefactoredProgram.Run(changed).Trim());
    }

    [Theory]
    [InlineData("print")]
    [InlineData("string")]
    [InlineData("spawn")]
    [InlineData("json")]
    public async Task ANameThatIsAGlobal(string newName)
    {
        await using var session = await LspSession.StartAsync([(Main, Greet), .. Package]);
        await session.OpenAsync(Main);

        Assert.Contains($"'{newName}' is a global of the standard library or a package", await session.RenameRefusalAsync("at", newName));
    }

    [Theory]
    [InlineData("declare class Actor end")]
    [InlineData("declare enum Actor First Second end")]
    public async Task ATypeOfAPackageThatIsATable(string declaration)
    {
        await using var session = await LspSession.StartAsync([(Main, Greet), Package[0], ("nebra_modules/host/init.d.neb", declaration + "\n")]);
        await session.OpenAsync(Main);

        Assert.Contains("'Actor' is a global of the standard library or a package", await session.RenameRefusalAsync("at", "Actor"));
    }

    [Theory]
    [InlineData("declare interface Actor name: string end")]
    [InlineData("declare module \"host\"\n    class Actor end\nend")]
    public async Task ATypeOfAPackageThatIsNoGlobal(string declaration)
    {
        await using var session = await LspSession.StartAsync([(Main, Greet), Package[0], ("nebra_modules/host/init.d.neb", declaration + "\n")]);
        await session.OpenAsync(Main);

        Assert.NotNull(await session.RenameEditAsync("at", "Actor"));
    }

    [Theory]
    [InlineData("declare class Actor end")]
    [InlineData("declare enum Actor First Second end")]
    [InlineData("declare function Actor(): nil")]
    [InlineData("declare Actor: number")]
    public async Task AGlobalTheProjectDeclares(string declaration)
    {
        await using var session = await LspSession.StartAsync((Main, Greet), ("src/host.d.neb", declaration + "\n"));
        await session.OpenAsync(Main);

        Assert.Contains("there already is a global 'Actor', at src/host.d.neb:1", await session.RenameRefusalAsync("at", "Actor"));
    }
}
