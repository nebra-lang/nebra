using Nebra.Configuration;
using Nebra.LPS.Tests.Harness;
using Nebra.LPS.Tests.Programs;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>
/// Classes that take over default methods from the interfaces of a package with a
/// <c>runtime_global</c>, whose files only the package itself can load.
/// </summary>
public sealed class RuntimeGlobalDefaultsTests : IDisposable
{
    private const string Loader = """
        local loaded = {}
        local function load(name)
            local path = name == "orm" and "init" or name:gsub("^orm/", "")
            if loaded[path] then return loaded[path] end
            print("loads " .. path)
            local file = io.open(ROOT .. path .. ".lua") and path or path .. "/init"
            loaded[path] = assert(loadfile(ROOT .. file .. ".lua", "t", setmetatable({ require = load, load_module = load }, { __index = _G })))() or true
            return loaded[path]
        end
        load("orm")
        require = function(name) error("cannot load " .. name) end
        dofile(PROGRAM)
        """;

    private readonly CommandLineWorkspace _workspace = new();

    public RuntimeGlobalDefaultsTests()
    {
        _workspace.Write("orm/src/init.neb", """
            local greeting = "hello "
            export interface Named
                name: string
                method hello(): string return greeting .. self.name end
            end
            export { Aged } from "./util/aged"
            """);
        _workspace.Write("orm/src/util/aged.neb", """
            local unit = " years"
            export interface Aged
                age: number
                method old(): string return self.age .. unit end
            end
            """);
        _workspace.Write("orm/src/util/deep/init.neb", """
            local unit = " deep"
            interface Base
                method how(): string return "how" .. unit end
            end
            export interface Deep extends Base
                function plain(x: number): string return "plain" .. unit .. x end
            end
            """);
        _workspace.Write("app/src/main.neb", """
            import { Named, Aged } from "orm"
            import type { Deep } from "orm/util/deep"
            class User implements Named, Aged, Deep
                name: string = "x"
                age: number = 3
            end
            local user = new User()
            print(user:hello(), user:old())
            print(user:how(), User.plain(2))
            """);
    }

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData(true, "", "")]
    [InlineData(false, "", "")]
    [InlineData(false, "minify = true\n", "[mangle]\nenabled = true\nmangle_top_level = true\nkeep_function_names = false\n")]
    [InlineData(false, "", "[code]\nimport_statement = \"load_module(%s) or nil\"\n")]
    public void AreReadFromTheGlobal(bool fromSource, string settings, string sections)
    {
        _workspace.Write("orm/nebra.toml", $"name = \"orm\"\nruntime_global = \"Studio.Orm\"\n{settings}{sections}");
        Assert.Empty(_workspace.Succeed("orm", "build").Errors);
        if (!fromSource) _workspace.Write("orm/out/nebra.toml", "name = \"orm\"\nsource = \".\"\nruntime_global = \"Studio.Orm\"\n");
        _workspace.Write("app/nebra.toml", $"name = \"app\"\n[dependencies]\norm = \"file:../orm{(fromSource ? "" : "/out")}\"\n");
        _workspace.Succeed("app", "install");
        Assert.Empty(_workspace.Succeed("app", "build").Errors);

        var paths = $"ROOT = [[{_workspace.PathOf("orm/out")}/]]\nPROGRAM = [[{_workspace.PathOf("app/out/main.lua")}]]\n";
        _workspace.Write("run/main.lua", paths + Loader);

        Assert.Equal("loads init\nloads util/aged\nhello x\t3 years\nloads util/deep/init\nhow deep\tplain deep2\n", LuaInterpreter.Run(LuaVersion.Lua54, _workspace.PathOf("run")));
    }

    [Fact]
    public void ThePackageItselfLoadsItsModules()
    {
        _workspace.Write("orm/nebra.toml", "name = \"orm\"\nruntime_global = \"Orm\"\n");
        _workspace.Write("orm/src/util/user.neb", "import { Named } from \"../init\"\nexport class User implements Named\n    name: string = \"x\"\nend\n");

        _workspace.Succeed("orm", "build");

        Assert.Contains("return require(\"init\").__default_Named_hello(self, ...)", _workspace.Read("orm/out/util/user.lua"));
    }

    [Fact]
    public void SetTheGlobalWithoutAnyOtherExport()
    {
        _workspace.Write("orm/nebra.toml", "name = \"orm\"\nruntime_global = \"Orm\"\n");
        _workspace.Write("orm/src/init.neb", "export interface Named\n    method hello(): string return \"hello\" end\nend\n");

        Assert.Empty(_workspace.Succeed("orm", "build").Errors);
        Assert.Contains("_G[\"Orm\"] = __nebra_exports", _workspace.Read("orm/out/init.lua"));
    }
}
