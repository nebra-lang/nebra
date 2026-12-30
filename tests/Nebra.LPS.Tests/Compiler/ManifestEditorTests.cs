using Nebra.PackageManager;

namespace Nebra.LPS.Tests.Compiler;

public sealed class ManifestEditorTests
{
    [Theory]
    [InlineData("", "[dependencies]\nlib = \"new\"\n")]
    [InlineData("name = \"app\"", "name = \"app\"\n\n[dependencies]\nlib = \"new\"\n")]
    [InlineData("name = \"app\"\r\n", "name = \"app\"\r\n\r\n[dependencies]\r\nlib = \"new\"\r\n")]
    [InlineData("[dependencies]\na = \"1\" # pinned\n\n# rules\n[rules]\n", "[dependencies]\na = \"1\" # pinned\nlib = \"new\"\n\n# rules\n[rules]\n")]
    [InlineData("[dependencies]", "[dependencies]\nlib = \"new\"")]
    [InlineData("[dependencies]\n\n[rules]\n", "[dependencies]\nlib = \"new\"\n\n[rules]\n")]
    [InlineData("dependencies = {}\n", "dependencies = { lib = \"new\" }\n")]
    [InlineData("dependencies = { a = \"1\" }\n", "dependencies = { a = \"1\", lib = \"new\" }\n")]
    [InlineData("dependencies.a = \"1\"\n[rules]\n", "dependencies.a = \"1\"\ndependencies.lib = \"new\"\n[rules]\n")]
    [InlineData("[dependencies.a]\ngit = \"1\"\n", "[dependencies.a]\ngit = \"1\"\n\n[dependencies]\nlib = \"new\"\n")]
    public void ANewDependencyIsAddedWhereTheOthersAre(string manifest, string expected)
    {
        Assert.Equal(expected, ManifestEditor.AddOrUpdate(manifest, DependencyGroup.Runtime, "lib", "new"));
    }

    [Theory]
    [InlineData("[dependencies]\nlib = \"old\"   # why\nb = \"1\"\n", "[dependencies]\nlib = \"new\"   # why\nb = \"1\"\n")]
    [InlineData("[dependencies]\n'lib' = { git = \"old\", tag = \"v1\" }\n", "[dependencies]\n'lib' = \"new\"\n")]
    [InlineData("dependencies = { lib = \"old\", b = \"1\" }\n", "dependencies = { lib = \"new\", b = \"1\" }\n")]
    [InlineData("dependencies.lib = \"old\"\n", "dependencies.lib = \"new\"\n")]
    [InlineData("name = \"app\"\n[dependencies.lib]\ngit = \"old\"\n", "name = \"app\"\n\n[dependencies]\nlib = \"new\"\n")]
    [InlineData("[dependencies]\nlib.git = \"old\"\nlib.tag = \"v1\"\n", "[dependencies]\nlib = \"new\"\n")]
    public void ADependencyThatIsThereIsReplaced(string manifest, string expected)
    {
        Assert.Equal(expected, ManifestEditor.AddOrUpdate(manifest, DependencyGroup.Runtime, "lib", "new"));
    }

    [Theory]
    [InlineData("[dependencies]\na = \"1\"\nlib = \"old\" # why\nb = \"1\"", "[dependencies]\na = \"1\"\nb = \"1\"")]
    [InlineData("[dev_dependencies]\n\"lib\" = \"old\"", "[dev_dependencies]\n")]
    [InlineData("dependencies = { lib = \"old\" }\n", "dependencies = {  }\n")]
    [InlineData("dependencies = { lib = \"old\", b = \"1\" }\n", "dependencies = { b = \"1\" }\n")]
    [InlineData("dependencies = { a = \"1\", lib = \"old\", b = \"1\" }\n", "dependencies = { a = \"1\", b = \"1\" }\n")]
    [InlineData("[dependencies.lib]\ngit = \"old\"\n[rules]\n", "[rules]\n")]
    public void ADependencyIsRemovedWithoutTouchingTheRest(string manifest, string expected)
    {
        Assert.Equal(expected, ManifestEditor.Remove(manifest, "lib", DependencyGroup.Runtime, DependencyGroup.Dev));
    }

    [Fact]
    public void RemovingWhatIsNotDeclaredChangesNothing()
    {
        Assert.Null(ManifestEditor.Remove("[dependencies]\nother = \"1\"\n", "lib", DependencyGroup.Runtime));
        Assert.Null(ManifestEditor.Remove("[dev_dependencies]\nlib = \"1\"\n", "lib", DependencyGroup.Runtime));
    }

    [Fact]
    public void ScopedNamesAreQuoted()
    {
        Assert.Equal("[dependencies]\n\"@own/lib\" = \"^1\"\n", ManifestEditor.AddOrUpdate("", DependencyGroup.Runtime, "@own/lib", "^1"));
    }

    [Fact]
    public void ABrokenManifestIsReportedAndNotEdited()
    {
        Assert.Throws<PackageManagerException>(() => ManifestEditor.AddOrUpdate("name = \n", DependencyGroup.Runtime, "lib", "new"));
    }
}
