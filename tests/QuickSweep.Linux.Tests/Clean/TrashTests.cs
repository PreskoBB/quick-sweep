using QuickSweep.Core;
using QuickSweep.Core.Cleaner;
using QuickSweep.Native;
using Xunit;

namespace QuickSweep.Linux.Tests.Clean;

public class TrashTests
{
    const string Home = "~/.local/share/Trash";

    [LinuxFact]
    public void MovingToTheTrashCanBeTakenBack()
    {
        using var box = new Box();
        box.File("~/.cache/uv/My stuff ü #1/f", "kept");
        var item = box.Item("dev-caches", "~/.cache/uv/My stuff ü #1");
        var r = box.Delete(item, force: true);

        Assert.True(r.Success, r.Message);
        Assert.Equal(DeleteMode.Recycle, r.Mode);
        Assert.False(Directory.Exists(item.Path));
        Assert.Equal("kept", File.ReadAllText(box.P($"{Home}/files/My stuff ü #1/f")));
        var info = File.ReadAllLines(box.P($"{Home}/info/My stuff ü #1.trashinfo"));
        Assert.Equal("[Trash Info]", info[0]);
        Assert.Equal(item.Path, Uri.UnescapeDataString(info[1]["Path=".Length..]));
        Assert.Contains("%20", info[1]);
        Assert.Matches(@"^DeletionDate=\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d$", info[2]);
    }

    [LinuxFact]
    public void TwoItemsOfOneNameBothSurvive()
    {
        using var box = new Box();
        box.File($"{Home}/files/build/old", "earlier");
        box.File($"{Home}/info/build.trashinfo", "[Trash Info]\n");
        box.File("~/.cache/uv/build/new", "later");
        Assert.True(box.Delete(box.Item("dev-caches", "~/.cache/uv/build"), force: true).Success);
        Assert.Equal("earlier", File.ReadAllText(box.P($"{Home}/files/build/old")));
        Assert.Equal("later", File.ReadAllText(box.P($"{Home}/files/build.2/new")));
    }

    [LinuxFact]
    public void ACacheFolderSentToTheTrashStaysAsAFolder()
    {
        using var box = new Box();
        box.File("~/.cache/thumbnails/large/a");
        box.File("~/.cache/thumbnails/b");
        var r = box.Delete(box.Item("thumbnails", "~/.cache/thumbnails"), force: true);
        Assert.True(r.Success, r.Message);
        Assert.True(Directory.Exists(box.P("~/.cache/thumbnails")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(box.P("~/.cache/thumbnails")));
        Assert.True(File.Exists(box.P($"{Home}/files/large/a")));
        Assert.True(File.Exists(box.P($"{Home}/files/b")));
    }

    [LinuxFact]
    public void EmptyingTheTrashRemovesItemAndRecordAndFollowsNoLink()
    {
        using var box = new Box();
        var doc = box.Precious("~/Documents/thesis.txt");
        box.File($"{Home}/files/old-project/a");
        box.Link($"{Home}/files/old-project/docs", "~/Documents");
        box.File($"{Home}/info/old-project.trashinfo");
        box.Link($"{Home}/files/link", "~/Documents");
        var results = box.Deleter().Run(box.Items("trash"), false, null, default);
        Assert.All(results, r => Assert.True(r.Success, r.Path + ": " + r.Message));
        Assert.Empty(Directory.EnumerateFileSystemEntries(box.P($"{Home}/files")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(box.P($"{Home}/info")));
        Box.AssertIntact(doc);
        Assert.True(Categories.All().Single(c => c.Id == "trash").AskFirst);
    }

    [LinuxFact]
    public void WhatIsInTheTrashIsNotTrashedAgain()
    {
        using var box = new Box();
        box.File($"{Home}/files/x");
        var r = box.Delete(box.Item("trash", $"{Home}/files/x"), force: true);
        Assert.False(r.Success);
        Assert.True(File.Exists(box.P($"{Home}/files/x")));
    }

    [LinuxFact]
    public void ARepositoryInTheTrashIsKept()
    {
        using var box = new Box();
        box.File($"{Home}/files/project/.git/HEAD");
        var item = box.Item("trash", $"{Home}/files/project");
        Assert.False(item.Selectable);
        Assert.StartsWith("refused", box.Delete(item).Message);
    }

    [LinuxFact]
    public void ATrashFolderThatIsALinkIsNotUsed()
    {
        using var box = new Box();
        box.Dir("outside/elsewhere");
        box.Link($"{Home}/files", "outside/elsewhere");
        box.File("~/.cache/uv/build/new");
        var r = box.Delete(box.Item("dev-caches", "~/.cache/uv/build"), force: true);
        Assert.False(r.Success);
        Assert.True(File.Exists(box.P("~/.cache/uv/build/new")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(box.P("outside/elsewhere")));
    }

    [SudoFact, Trait("Needs", "Sudo")]
    public void AnotherDriveHasItsOwnTrash()
    {
        using var box = new Box();
        box.Dir("outside/drive");
        box.MountTmpfs("outside/drive");
        box.File("outside/drive/proj/build/out", "x");
        box.Settings.ExtraScanFolders.Add(new ScanFolder { Pattern = box.Outside + "/drive/proj/build" });

        var item = box.Item("extra-folders", "outside/drive/proj/build");
        Assert.True(item.Selectable, item.Denied);
        var r = box.Delete(item);

        Assert.True(r.Success, r.Message);
        var trash = box.P($"outside/drive/.Trash-{LinuxFs.geteuid()}");
        Assert.True(File.Exists(trash + "/files/build/out"));
        Assert.Contains("Path=proj/build\n", File.ReadAllText(trash + "/info/build.trashinfo"));
    }
}
