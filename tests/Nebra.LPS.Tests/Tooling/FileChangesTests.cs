namespace Nebra.LPS.Tests.Tooling;

public sealed class FileChangesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("nebra-file-changes").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string PathOf(string name) => Path.Combine(_root, name);

    private Dictionary<string, string> Content() =>
        Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories).ToDictionary(path => path, path => File.Exists(path) ? File.ReadAllText(path) : "");

    private void Change(FileChanges changes)
    {
        changes.CreateDirectory(PathOf("backup/deep"));
        File.WriteAllText(PathOf("backup/deep/copy"), "copy");
        changes.Move(PathOf("old"), PathOf("new"));
        changes.Write(PathOf("new"), "changed"u8.ToArray());
        changes.Write(PathOf("created"), "created"u8.ToArray());
    }

    [Fact]
    public void WhatWasChangedBeforeAFailureIsUndone()
    {
        File.WriteAllText(PathOf("old"), "text");
        var before = Content();

        using (var changes = new FileChanges())
        {
            Change(changes);
            var failure = Assert.Throws<IOException>(() => changes.CreateDirectory(PathOf("new/inside")));
            Assert.Equal($"'{PathOf("new")}' is a file, not a directory", failure.Message);
        }

        Assert.Equal(before, Content());
    }

    [Fact]
    public void FinishedChangesStay()
    {
        File.WriteAllText(PathOf("old"), "text");

        using (var changes = new FileChanges())
        {
            Change(changes);
            changes.Finish();
        }

        Assert.Equal("changed", File.ReadAllText(PathOf("new")));
        Assert.True(File.Exists(PathOf("created")) && File.Exists(PathOf("backup/deep/copy")) && !File.Exists(PathOf("old")));
    }
}
