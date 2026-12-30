using Nebra.Compiler;
using Nebra.Configuration;

namespace Nebra.LPS.Tests.Compiler;

public sealed class OutputCleanerTests
{
    private readonly string _root = Directory.CreateTempSubdirectory("nebra-clean").FullName;

    private static readonly DateTime Now = DateTime.UtcNow;

    private readonly BuildRecord _record;

    public OutputCleanerTests() => _record = BuildRecord.Of(_root);

    private string Write(string path, DateTime written)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "x");
        File.SetLastWriteTimeUtc(full, written);
        return full;
    }

    private string? Clean(string output = "out", string source = "src", Action<Config>? configure = null, params string[] written)
    {
        var config = new Config { Output = output, Source = source };
        configure?.Invoke(config);
        return new OutputCleaner(config, _root, _record, Now).Clean([.. written]);
    }

    /// <summary>A file that was there before the build and that no build wrote.</summary>
    private string Foreign(string path) => Write(path, Now.AddHours(-1));

    /// <summary>A file an earlier build wrote.</summary>
    private string Old(string path)
    {
        var full = Foreign(path);
        _record.Add([full], []);
        return full;
    }

    [Fact]
    public void FilesFromEarlierBuildsAreRemoved()
    {
        var stale = Old("out/stale.lua");
        var nested = Old("out/deleted/module.lua");

        Assert.Null(Clean());
        Assert.False(File.Exists(stale));
        Assert.False(File.Exists(nested));
        Assert.False(Directory.Exists(Path.Combine(_root, "out/deleted")));
        Assert.True(Directory.Exists(Path.Combine(_root, "out")));
    }

    [Fact]
    public void FilesWrittenSinceTheBuildStartedStay()
    {
        var script = Write("out/generated/by-script.lua", Now.AddSeconds(1));

        Assert.Null(Clean());
        Assert.True(File.Exists(script));
    }

    [Fact]
    public void AMissingDirectoryIsFine()
    {
        Assert.Null(Clean());
    }

    [Theory]
    [InlineData(".", "src")]
    [InlineData("..", "src")]
    [InlineData("src", "src")]
    [InlineData("code", "code/src")]
    public void ADirectoryThatIsNotItsOwnIsLeftAlone(string output, string source)
    {
        var kept = Old(Path.Combine(source, "main.neb"));

        Assert.NotNull(Clean(output, source));
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public void ADirectoryHoldingAProjectIsLeftAlone()
    {
        var manifest = Old("out/nebra.toml");

        Assert.NotNull(Clean());
        Assert.True(File.Exists(manifest));
    }

    [Fact]
    public void ADirectoryHoldingPackagesIsLeftAlone()
    {
        var package = Old("out/nebra_modules/a/init.neb");

        Assert.NotNull(Clean());
        Assert.True(File.Exists(package));
    }

    [Fact]
    public void ASymbolicLinkedDirectoryIsLeftAlone()
    {
        var kept = Old("elsewhere/keep.lua");
        Directory.CreateSymbolicLink(Path.Combine(_root, "out"), Path.Combine(_root, "elsewhere"));
        _record.Add([Path.Combine(_root, "out/keep.lua")], []);

        Assert.NotNull(Clean());
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public void ALinkInsideTheDirectoryIsNotFollowed()
    {
        var kept = Old("elsewhere/keep.lua");
        Old("out/stale.lua");
        Directory.CreateSymbolicLink(Path.Combine(_root, "out/link"), Path.Combine(_root, "elsewhere"));

        Assert.Null(Clean());
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public void HiddenEntriesStay()
    {
        var repository = Foreign("out/.git/config");
        var marker = Foreign("out/.nojekyll");
        var stale = Old("out/stale.lua");

        Assert.Null(Clean());
        Assert.True(File.Exists(repository));
        Assert.True(File.Exists(marker));
        Assert.False(File.Exists(stale));
    }

    [Fact]
    public void TheOutputOfRemovedSourcesIsDeletedWithItsEmptyDirectories()
    {
        var kept = Old("out/area/kept.lua");
        var removed = new[] { Old("out/area/gone.lua"), Old("out/area/gone.lua.map"), Old("out/other/deep/gone.lua") };

        OutputCleaner.RemoveOutputOf(["area/gone.neb", "other/deep/gone.neb", "never/built.neb"], Path.Combine(_root, "out"), _record);

        Assert.True(File.Exists(kept));
        Assert.All(removed, path => Assert.False(File.Exists(path)));
        Assert.False(Directory.Exists(Path.Combine(_root, "out/other")));
    }

    [Fact]
    public void WhatNoBuildWroteStays()
    {
        var stale = Old("out/area/stale.lua");
        var foreign = new[] { "out/written.md", "out/area/stale.txt", "out/pkg/nebra.toml", "out/pkg/src/main.lua" }.Select(Foreign).ToList();

        Assert.Equal("the output directory 'out' holds files that no known build of this project wrote, so they stay: 'area/stale.txt', 'pkg/nebra.toml', 'pkg/src/main.lua' and 1 more. Delete what an older version of Nebra left there", Clean());
        Assert.False(File.Exists(stale));
        Assert.All(foreign, file => Assert.True(File.Exists(file)));

        Assert.Null(Clean());
        Assert.All(foreign, file => Assert.True(File.Exists(file)));
    }

    [Fact]
    public void AFileThatWasChangedSinceIsNoOutputAnymore()
    {
        var changed = Old("out/changed.lua");
        File.WriteAllText(changed, "by hand");
        File.SetLastWriteTimeUtc(changed, Now.AddHours(-1));

        Clean();

        Assert.True(File.Exists(changed));
    }

    [Fact]
    public void WhatTheBuildWritesAgainIsNotDeleted()
    {
        var written = Old("out/main.lua");
        var stale = Old("out/stale.lua");

        Assert.Null(Clean(written: written));
        Assert.True(File.Exists(written));
        Assert.False(File.Exists(stale));
    }

    [Fact]
    public void ADirectoryThatIsLeftAloneIsOnlyMentionedWithSomethingToRemove()
    {
        var main = Old("main.lua");
        Foreign("other.lua");

        Assert.Null(Clean(".", ".", written: main));
        Assert.Equal("not clearing the output directory '.': it is not a subdirectory of the project. 'main.lua' of earlier builds stayed there", Clean(".", "."));
        Assert.True(File.Exists(main));
    }

    [Fact]
    public void TheOutputOfARemovedSourceStaysWhenNoBuildWroteIt()
    {
        var foreign = Foreign("out/gone.lua");

        OutputCleaner.RemoveOutputOf(["gone.neb"], Path.Combine(_root, "out"), _record);

        Assert.True(File.Exists(foreign));
    }

    [Fact]
    public void ALinkThatReplacedADirectoryOfTheOutputIsNotFollowed()
    {
        if (OperatingSystem.IsWindows()) return;

        Old("out/area/module.lua");
        Directory.Move(Path.Combine(_root, "out/area"), Path.Combine(_root, "area"));
        Directory.CreateSymbolicLink(Path.Combine(_root, "out/area"), "../area");

        Clean();

        Assert.True(File.Exists(Path.Combine(_root, "area/module.lua")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{ \"out/kept.lua\": 1 }")]
    [InlineData("{ \"out/kept.lua\": \"0\", \"../kept.lua\": \"0\", \"\\u0000\": \"0\" }")]
    public void ARecordThatCannotBeReadHoldsNothing(string text)
    {
        var kept = Foreign("out/kept.lua");
        Write(".nebra/output.json", Now);
        File.WriteAllText(Path.Combine(_root, ".nebra/output.json"), text);

        Assert.False(BuildRecord.Of(_root).HoldsFile(kept));
    }

    [Theory]
    [InlineData("nebra_modules", "nebra_modules/lib/init.lua")]
    [InlineData("nebra_modules/lib", "nebra_modules/lib/init.lua")]
    [InlineData(".git", ".git/objects/pack")]
    [InlineData(".git/hooks", ".git/hooks/pre-commit")]
    [InlineData("assets", "assets/logo.png")]
    [InlineData("assets/images", "assets/images/logo.png")]
    [InlineData("static", "static/logo.png")]
    [InlineData("annotations", "annotations/logged.neb")]
    [InlineData("types", "types/host.d.neb")]
    [InlineData("libs", "libs/host.d.neb")]
    [InlineData("tests", "tests/first_test.neb")]
    [InlineData("config", "config/base.toml")]
    [InlineData("src/game", "src/game/player.neb")]
    [InlineData("./src/../assets/", "assets/logo.png")]
    public void WhatABuildNeedsIsLeftAlone(string output, string file)
    {
        var kept = Old(file);
        Directory.CreateDirectory(Path.Combine(_root, "src"));

        Assert.NotNull(Clean(output, configure: config =>
        {
            config.Assets["assets"] = "assets";
            config.Assets["static/logo.png"] = "logo.png";
            config.Annotations = ["annotations/logged.neb"];
            config.Globals = ["types"];
            config.Code.Libs = ["libs"];
            config.Test.Dirs = ["tests"];
            config.Extends = ["config/base.toml"];
        }));
        Assert.True(File.Exists(kept));
    }

    [Theory]
    [InlineData("out", ".")]
    [InlineData("src/out", "src")]
    [InlineData(".build", "src")]
    [InlineData("assets/../out", "src")]
    public void ADirectoryNextToWhatABuildNeedsIsCleared(string output, string source)
    {
        var stale = Old(Path.Combine(output, "stale.lua"));
        Old(Path.Combine(output, "game.d.neb"));
        Directory.CreateDirectory(Path.Combine(_root, "assets"));

        Assert.Null(Clean(output, source, config =>
        {
            config.Assets["assets"] = "assets";
            config.Assets["."] = "project";
        }));
        Assert.False(File.Exists(stale));
    }

    [Fact]
    public void ALinkOnTheWayToTheDirectoryIsNotFollowedOutOfTheProject()
    {
        if (OperatingSystem.IsWindows()) return;

        var elsewhere = Directory.CreateTempSubdirectory("nebra-clean-elsewhere").FullName;
        File.WriteAllText(Path.Combine(elsewhere, "keep.lua"), "x");
        File.SetLastWriteTimeUtc(Path.Combine(elsewhere, "keep.lua"), Now.AddHours(-1));
        Directory.CreateSymbolicLink(Path.Combine(_root, "link"), Path.GetDirectoryName(elsewhere)!);
        var source = Old("src/main.lua");
        Directory.CreateSymbolicLink(Path.Combine(_root, "here"), ".");
        _record.Add([Path.Combine(_root, "link", Path.GetFileName(elsewhere), "keep.lua"), Path.Combine(_root, "here/src/main.lua")], []);

        Assert.NotNull(Clean("link/" + Path.GetFileName(elsewhere)));
        Assert.NotNull(Clean("here/src"));
        Assert.True(File.Exists(Path.Combine(elsewhere, "keep.lua")));
        Assert.True(File.Exists(source));
    }
}
