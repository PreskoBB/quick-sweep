using System.Net.Sockets;
using System.Text;
using QuickSweep.Core;
using QuickSweep.Core.Cleaner;
using QuickSweep.Native;
using Xunit;

namespace QuickSweep.Linux.Tests.Clean;

/// <summary>The deleter against everything that could make it delete the wrong thing. All inside a sandbox.</summary>
public class DeleterAttackTests
{
    const string Cache = "~/.cache/thumbnails";

    static CleanItem Thumbnails(Box box) => box.Item("thumbnails", Cache);

    [LinuxFact]
    public void EmptiesACacheFolderAndKeepsTheFolder()
    {
        using var box = new Box();
        box.File(Cache + "/large/a.png", new string('a', 9000));
        box.File(Cache + "/normal/b.png", new string('b', 9000));
        var item = Thumbnails(box);
        Assert.True(item.Bytes >= 18000);

        var r = box.Delete(item);

        Assert.True(r.Success, r.Message);
        Assert.Equal("emptied", r.Message);
        Assert.Equal(item.Bytes, r.Bytes);
        Assert.True(Directory.Exists(box.P(Cache)), "the category folder itself must stay");
        Assert.Empty(Directory.EnumerateFileSystemEntries(box.P(Cache)));
        Assert.Contains(box.P(Cache), File.ReadAllText(Paths.File("deletions.log")));
    }

    [LinuxFact]
    public void DryRunChangesNothing()
    {
        using var box = new Box();
        var f = box.File(Cache + "/large/a.png");
        var r = box.Deleter(dry: true).Run(new[] { Thumbnails(box) }, false, null, default)[0];
        Assert.True(r.Success);
        Assert.StartsWith("dry run", r.Message);
        Assert.True(File.Exists(f));
    }

    [LinuxFact]
    public void DryRunIsTheDefaultOfTheSettings()
    {
        using var box = new Box();
        box.Settings.CleanerDryRun = true;
        var f = box.File(Cache + "/a.png");
        var r = new Deleter(box.Context()).Run(new[] { Thumbnails(box) }, false, null, default)[0];
        Assert.StartsWith("dry run", r.Message);
        Assert.True(File.Exists(f));
        Assert.True(new AppSettings().CleanerDryRun);
    }

    [LinuxFact]
    public void AHandMadeItemCanNotPointTheDeleterAnywhereElse()
    {
        using var box = new Box();
        var doc = box.Precious("~/Documents/thesis.txt");
        var key = box.Precious("~/.ssh/id_test");
        var app = box.Precious("~/.config/app/settings.ini");
        var project = box.Precious("~/projects/thing/main.c");
        var outside = box.Precious();
        box.File(Cache + "/a.png");
        foreach (var target in new[] { doc, key, app, project, outside, box.P("~/Documents"), box.P("~/projects/thing"), box.Home, box.P("~/.cache"), "/etc/hostname" })
            foreach (var category in new[] { "thumbnails", "dev-caches", "trash", "old-logs", "tmp-files", "extra-folders", "nonsense" })
            {
                var r = box.Delete(box.Hand(category, target));
                Assert.False(r.Success && r.Message != "already gone", $"{category} {target}: {r.Message}");
            }
        foreach (var f in new[] { doc, key, app, project, outside }) Box.AssertIntact(f);
        Assert.True(File.Exists(box.P(Cache + "/a.png")));
        // a path with ".." is refused even when it would resolve to something offered
        Assert.StartsWith("refused", box.Delete(box.Hand("thumbnails", box.Home + "/.cache/thumbnails/../thumbnails")).Message);
    }

    [LinuxFact]
    public void LinksInsideACacheAreRemovedAndTheirTargetsSurvive()
    {
        using var box = new Box();
        var doc = box.Precious("~/Documents/thesis.txt");
        var other = box.Precious();
        box.Link(Cache + "/to-documents", "~/Documents");
        box.Link(Cache + "/deep/er/to-file", other);
        box.File(Cache + "/a.png");
        var item = Thumbnails(box);
        Assert.Equal(2, item.LinksInside);

        var r = box.Delete(item);

        Assert.True(r.Success, r.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(box.P(Cache)));
        Box.AssertIntact(doc);
        Box.AssertIntact(other);
    }

    [LinuxFact]
    public void AChildItemThatIsALinkOnlyLosesTheLink()
    {
        using var box = new Box();
        var doc = box.Precious("~/Documents/thesis.txt");
        var link = box.Link("~/.cache/uv/shortcut", "~/Documents");
        var item = box.Item("dev-caches", link);
        Assert.True(item.IsLink);
        var r = box.Delete(item);
        Assert.True(r.Success, r.Message);
        Assert.False(Box.Exists(link));
        Box.AssertIntact(doc);
    }

    [LinuxTheory]
    [InlineData("~/.cache/pip")]           // an item of its own
    [InlineData("~/.cache/uv")]            // a folder whose entries are items
    public void ACacheFolderThatIsALinkIsNeverFollowed(string cacheFolder)
    {
        using var box = new Box();
        var doc = box.Precious("outside/precious/thesis.txt");
        box.Link(cacheFolder, "outside/precious");

        var item = box.Item("dev-caches", cacheFolder);
        Assert.False(item.Selectable);
        Assert.Contains("link", item.Denied);
        Assert.DoesNotContain(box.Items("dev-caches"), i => i.Path.EndsWith("thesis.txt"));
        Assert.StartsWith("refused", box.Delete(item).Message);
        Assert.StartsWith("refused", box.Delete(box.Hand("dev-caches", cacheFolder + "/thesis.txt")).Message);
        Box.AssertIntact(doc);
    }

    [LinuxFact]
    public void AFolderAboveACacheThatIsALinkIsRefused()
    {
        using var box = new Box();
        var doc = box.Precious("outside/mozilla/firefox/p/cache2/thesis.txt");
        box.Link("~/.cache/mozilla", "outside/mozilla");
        var item = box.Item("browser-cache", "~/.cache/mozilla/firefox/p/cache2");
        Assert.False(item.Selectable);
        Assert.StartsWith("refused", box.Delete(item).Message);
        Box.AssertIntact(doc);
    }

    // ---- things that change while the deleter works -------------------------------------------------------------------------

    [LinuxFact]
    public void AFolderSwappedForALinkAfterListingIsNotFollowed()
    {
        using var box = new Box();
        var doc = box.Precious("outside/precious/thesis.txt");
        box.File(Cache + "/sub/a.png");
        var item = Thumbnails(box);
        bool swapped = false;
        var r = box.Delete(item, afterList: (dir, names) =>
        {
            if (dir != box.P(Cache) || swapped) return;
            swapped = true;
            Directory.Move(box.P(Cache + "/sub"), box.P("outside/moved-sub"));
            box.Link(Cache + "/sub", "outside/precious");
        });
        Assert.True(swapped);
        Box.AssertIntact(doc);
        Assert.False(Box.Exists(box.P(Cache + "/sub")), r.Message);   // the link itself is gone
        Assert.True(File.Exists(box.P("outside/moved-sub/a.png")));
    }

    [LinuxFact]
    public void AFolderSwappedForALinkBetweenLookingAndOpeningIsNotFollowed()
    {
        using var box = new Box();
        var doc = box.Precious("outside/precious/thesis.txt");
        box.File(Cache + "/sub/a.png");
        var item = Thumbnails(box);
        bool swapped = false;
        var r = box.Delete(item, beforeOpen: dir =>
        {
            if (swapped || !dir.EndsWith("/sub")) return;
            swapped = true;
            Directory.Move(dir, box.P("outside/moved-sub"));
            box.Link(dir, "outside/precious");
        });
        Assert.True(swapped);
        Assert.False(r.Success);
        Assert.Contains("changed", r.Message);
        Box.AssertIntact(doc);
    }

    [LinuxFact]
    public void AFileSwappedForALinkAfterListingLosesOnlyTheLink()
    {
        using var box = new Box();
        var doc = box.Precious();
        box.File(Cache + "/a.png");
        var r = box.Delete(Thumbnails(box), afterList: (dir, _) =>
        {
            File.Delete(box.P(Cache + "/a.png"));
            box.Link(Cache + "/a.png", doc);
        });
        Assert.True(r.Success, r.Message);
        Box.AssertIntact(doc);
    }

    [LinuxTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFolderRenamedAwayWhileItIsEmptiedStopsTheWork(bool linkInItsPlace)
    {
        using var box = new Box();
        box.File("~/.cache/thumbnails/large/1.png");
        box.File("~/.cache/thumbnails/large/2.png");
        var doc = box.Precious("outside/precious/large/1.png");
        var item = Thumbnails(box);
        var moved = box.P("~/Documents/rescued");
        box.Dir("~/Documents");
        var r = box.Delete(item, afterList: (dir, _) =>
        {
            if (!dir.EndsWith("/large")) return;
            // the whole cache folder is taken away: what was in it now belongs to the user again
            Directory.Move(box.P(Cache), moved);
            if (linkInItsPlace) box.Link(Cache, "outside/precious");
        });
        Assert.False(r.Success);
        Assert.Contains("moved", r.Message);
        Assert.True(File.Exists(moved + "/large/1.png"));
        Assert.True(File.Exists(moved + "/large/2.png"));
        Box.AssertIntact(doc);
    }

    [LinuxFact]
    public void TheParentRenamedAwayStopsTheWork()
    {
        using var box = new Box();
        box.File("~/.cache/uv/archive/x/1");
        var item = box.Item("dev-caches", "~/.cache/uv/archive");
        var moved = box.P("outside/uv-moved");
        var r = box.Delete(item, afterList: (dir, _) => { if (dir.EndsWith("/x")) Directory.Move(box.P("~/.cache/uv"), moved); });
        Assert.False(r.Success);
        Assert.True(File.Exists(moved + "/archive/x/1"));
    }

    [LinuxTheory]
    [InlineData("~/.cache/thumbnails")]      // the folder itself becomes a link
    [InlineData("~/.cache")]                 // a folder above it becomes a link
    public void SwappedForALinkBetweenScanAndDeleteIsRefused(string swap)
    {
        using var box = new Box();
        box.File(Cache + "/a.png");
        var doc = box.Precious("outside/precious/thumbnails/thesis.txt");
        var item = Thumbnails(box);
        Directory.Move(box.P(swap), box.P("outside/away"));
        box.Link(swap, swap.EndsWith("thumbnails") ? "outside/precious/thumbnails" : "outside/precious");
        var r = box.Delete(item);
        Assert.StartsWith("refused", r.Message);
        Box.AssertIntact(doc);
    }

    [LinuxFact]
    public void DocumentsMovedIntoTheCachesPlaceIsNotEmptied()
    {
        using var box = new Box();
        var doc = box.Precious("~/Documents/thesis.txt");
        box.File("~/.cache/uv/thing/a");
        var item = box.Item("dev-caches", "~/.cache/uv/thing");
        var deleter = box.Deleter();   // its guard knows the folders as they are now
        Directory.Delete(box.P("~/.cache/uv/thing"), true);
        Directory.Move(box.P("~/Documents"), box.P("~/.cache/uv/thing"));
        var r = deleter.Run(new[] { item }, false, null, default)[0];
        Assert.False(r.Success);
        Assert.Contains("same folder", r.Message);
        Box.AssertIntact(box.P("~/.cache/uv/thing/thesis.txt"));
    }

    [LinuxFact]
    public void DocumentsMovedThereAfterTheChecksIsNotEmptied()
    {
        using var box = new Box();
        box.Precious("~/Documents/thesis.txt");
        box.File("~/.cache/uv/thing/a");
        var item = box.Item("dev-caches", "~/.cache/uv/thing");
        var r = box.Delete(item, beforeOpen: path =>
        {
            if (path != item.Path) return;
            Directory.Delete(item.Path, true);
            Directory.Move(box.P("~/Documents"), item.Path);
        });
        Assert.False(r.Success);
        Assert.Contains("changed", r.Message);
        Box.AssertIntact(item.Path + "/thesis.txt");
    }

    [LinuxFact]
    public void AFileSwappedForAFolderAfterTheChecksIsNotEmptied()
    {
        using var box = new Box();
        var file = box.File("~/.cache/radv_builtin_shaders64", "shader");
        var item = box.Item("shader-caches", file);
        var r = box.Delete(item, beforeOpen: path => { File.Delete(path); box.Precious(path + "/thesis.txt"); });
        Assert.False(r.Success);
        Assert.Contains("changed", r.Message);
        Box.AssertIntact(file + "/thesis.txt");
    }

    // ---- mounts, owners, permissions -----------------------------------------------------------------------------------------

    [SudoFact, Trait("Needs", "Sudo")]
    public void ABindMountInsideACacheIsNeverEntered()
    {
        using var box = new Box();
        var doc = box.Precious("~/Documents/thesis.txt");
        box.File(Cache + "/a.png");
        box.Dir(Cache + "/sub/mnt");
        box.BindMount("~/Documents", Cache + "/sub/mnt");

        var item = Thumbnails(box);
        Assert.False(item.Selectable);
        Assert.Contains("mounted", item.Denied);
        Assert.StartsWith("refused", box.Delete(item).Message);
        Box.AssertIntact(doc);
    }

    [SudoFact, Trait("Needs", "Sudo")]
    public void ABindMountMadeAfterTheChecksIsStillNotEntered()
    {
        using var box = new Box();
        var doc = box.Precious("~/Documents/thesis.txt");
        box.File(Cache + "/sub/a.png");
        box.Dir(Cache + "/sub/mnt");
        var item = Thumbnails(box);
        bool mounted = false;
        var r = box.Delete(item, afterList: (dir, _) =>
        {
            if (mounted || dir != box.P(Cache)) return;
            mounted = true;
            box.BindMount("~/Documents", Cache + "/sub/mnt");
        });
        Assert.True(mounted);
        Assert.False(r.Success);
        Assert.Contains("mounted", r.Message);
        Box.AssertIntact(doc);
        Assert.False(File.Exists(box.P(Cache + "/sub/a.png")));   // the rest was cleaned
    }

    [SudoFact, Trait("Needs", "Sudo")]
    public void AnItemThatIsAMountOrReachedThroughOneIsRefused()
    {
        using var box = new Box();
        var doc = box.Precious("~/Documents/pictures/thesis.txt");
        box.Dir("~/.cache/uv/mounted");
        box.BindMount("~/Documents", "~/.cache/uv/mounted");
        Assert.False(box.Item("dev-caches", "~/.cache/uv/mounted").Selectable);
        Assert.StartsWith("refused", box.Delete(box.Hand("dev-caches", "~/.cache/uv/mounted")).Message);

        // Documents mounted at another place keeps its protection (the same folder under another name)
        box.Dir("outside/alias");
        box.BindMount("~/Documents", "outside/alias");
        box.Settings.ExtraScanFolders.Add(new ScanFolder { Pattern = box.Outside + "/alias/pictures" });
        var viaAlias = box.Item("extra-folders", "outside/alias/pictures");
        Assert.False(viaAlias.Selectable);
        Assert.Contains("same folder", viaAlias.Denied);
        Assert.StartsWith("refused", box.Delete(viaAlias, force: false).Message);
        Box.AssertIntact(doc);
    }

    [SudoFact, Trait("Needs", "Sudo")]
    public void WhatBelongsToRootStays()
    {
        using var box = new Box();
        var file = box.File(Cache + "/root-file");
        var inner = box.File(Cache + "/root-dir/inner");
        box.File(Cache + "/mine.png");
        Assert.Equal(0, TestPlace.Run("sudo", "-n", "chown", "-R", "root:root", file, box.P(Cache + "/root-dir")));

        var item = Thumbnails(box);
        Assert.Contains("another user", item.Note);
        var r = box.Delete(item);

        Assert.False(r.Success);
        Assert.Contains("another user", r.Message);
        Assert.True(File.Exists(file));
        Assert.True(File.Exists(inner));
        Assert.False(File.Exists(box.P(Cache + "/mine.png")));
    }

    [SudoFact, Trait("Needs", "Sudo")]
    public void AnItemThatBelongsToRootIsRefused()
    {
        using var box = new Box();
        box.File("~/.cache/uv/theirs/x");
        Assert.Equal(0, TestPlace.Run("sudo", "-n", "chown", "-R", "root:root", box.P("~/.cache/uv/theirs")));
        var item = box.Hand("dev-caches", "~/.cache/uv/theirs");
        Assert.Contains("another user", box.Delete(item).Message);
        Assert.True(File.Exists(box.P("~/.cache/uv/theirs/x")));
    }

    [SudoFact, Trait("Needs", "Sudo")]
    public void AnImmutableFileStays()
    {
        using var box = new Box();
        var stuck = box.File(Cache + "/stuck");
        box.File(Cache + "/mine.png");
        box.MakeImmutable(stuck);
        var r = box.Delete(Thumbnails(box));
        Assert.False(r.Success);
        Assert.Contains("immutable", r.Message);
        Assert.True(File.Exists(stuck));
        Assert.False(File.Exists(box.P(Cache + "/mine.png")));
    }

    [LinuxFact]
    public void AFolderWithoutPermissionStaysAndIsReported()
    {
        using var box = new Box();
        box.File(Cache + "/locked/secret");
        box.File(Cache + "/open/a.png");
        Assert.Equal(0, TestPlace.Run("chmod", "000", box.P(Cache + "/locked")));
        var item = Thumbnails(box);
        Assert.Contains("cannot be read", item.Note);
        var r = box.Delete(item);
        Assert.False(r.Success);
        Assert.Contains("no permission", r.Message);
        Assert.True(Directory.Exists(box.P(Cache + "/locked")));
        Assert.False(Box.Exists(box.P(Cache + "/open")));
    }

    [LinuxFact]
    public void PipesAndSocketsStayAndNothingHangs()
    {
        using var box = new Box();
        box.File(Cache + "/a.png");
        box.Dir(Cache + "/ipc");
        box.Pipe(Cache + "/ipc/pipe");
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        var socketPath = box.P(Cache + "/ipc/s");
        // socket paths are limited to 108 bytes: bind through the short /proc name of the folder
        int again = LinuxFs.Open(box.P(Cache + "/ipc"), LinuxFs.O_PATH | LinuxFs.O_DIRECTORY);
        socket.Bind(new UnixDomainSocketEndPoint($"/proc/self/fd/{again}/s"));
        LinuxFs.Close(again);

        var task = Task.Run(() => box.Delete(Thumbnails(box)));
        Assert.True(task.Wait(TimeSpan.FromSeconds(20)), "the delete hangs");

        Assert.False(task.Result.Success);
        Assert.Contains("socket or pipe", task.Result.Message);
        Assert.True(Box.Exists(socketPath));
        Assert.True(Box.Exists(box.P(Cache + "/ipc/pipe")));
        Assert.False(File.Exists(box.P(Cache + "/a.png")));
    }

    // ---- size and shape -----------------------------------------------------------------------------------------------------

    [LinuxFact]
    public void TenThousandFiles()
    {
        using var box = new Box();
        for (int d = 0; d < 20; d++)
        {
            box.Dir($"{Cache}/{d}");
            for (int f = 0; f < 500; f++) File.WriteAllText(box.P($"{Cache}/{d}/{f}"), "x");
        }
        var item = Thumbnails(box);
        Assert.Equal(10_000, item.Files);
        var r = box.Delete(item);
        Assert.True(r.Success, r.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(box.P(Cache)));
    }

    static void MakeDeep(string root, int depth, string name)
    {
        int fd = LinuxFs.Open(root, LinuxFs.O_RDONLY | LinuxFs.O_DIRECTORY);
        var bytes = Encoding.UTF8.GetBytes(name);
        for (int i = 0; i < depth; i++)
        {
            Assert.Equal(0, LinuxFs.MkdirAt(fd, bytes, 0x1C0));
            int next = LinuxFs.OpenAt(fd, bytes, LinuxFs.O_RDONLY | LinuxFs.O_DIRECTORY);
            Assert.True(next >= 0);
            LinuxFs.Close(fd);
            fd = next;
        }
        int file = LinuxFs.OpenAt(fd, "bottom"u8.ToArray(), LinuxFs.O_WRONLY | LinuxFs.O_CREAT, 0x180);
        LinuxFs.Write(file, "bottom"u8);
        LinuxFs.Close(file);
        LinuxFs.Close(fd);
    }

    [LinuxFact]
    public void AVeryDeepTreeLongerThanAnyPath()
    {
        using var box = new Box();
        box.Dir(Cache);
        MakeDeep(box.P(Cache), 1500, "deeper-and-deeper");   // about 27,000 characters of path
        var item = Thumbnails(box);
        Assert.Equal(1, item.Files);
        var r = box.Delete(item);
        Assert.True(r.Success, r.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(box.P(Cache)));
    }

    [LinuxFact]
    public void AnAbsurdlyDeepTreeIsReportedNotCrashedOn()
    {
        using var box = new Box();
        box.Dir(Cache);
        box.File(Cache + "/a.png");
        MakeDeep(box.P(Cache), 4100, "d");
        var r = box.Delete(box.Hand("thumbnails", Cache));
        Assert.False(r.Success);
        Assert.Contains("too deeply", r.Message);
    }

    [LinuxFact]
    public void NamesWithNewlinesAndNamesThatAreNotText()
    {
        using var box = new Box();
        box.Dir("~/.cache/uv");
        int uv = LinuxFs.Open(box.P("~/.cache/uv"), LinuxFs.O_RDONLY | LinuxFs.O_DIRECTORY);
        byte[] bad = { (byte)'b', (byte)'a', (byte)'d', 0xFF };
        // the same name read as ordinary text would be this one: a different file
        byte[] lookalike = Encoding.UTF8.GetBytes("bad\uFFFD");
        byte[] newline = Encoding.UTF8.GetBytes("two\nlines | OK");
        foreach (var name in new[] { bad, lookalike, newline })
        {
            Assert.Equal(0, LinuxFs.MkdirAt(uv, name, 0x1C0));
            int d = LinuxFs.OpenAt(uv, name, LinuxFs.O_RDONLY | LinuxFs.O_DIRECTORY);
            foreach (var inner in new[] { bad, newline })
            {
                int f = LinuxFs.OpenAt(d, inner, LinuxFs.O_WRONLY | LinuxFs.O_CREAT, 0x180);
                LinuxFs.Write(f, "x"u8);
                LinuxFs.Close(f);
            }
            LinuxFs.Close(d);
        }

        var items = box.Items("dev-caches");
        Assert.Equal(3, items.Count);
        var broken = Assert.Single(items, i => i.Path.EndsWith("bad\uDCFF"));
        var r = box.Delete(broken);

        Assert.True(r.Success, r.Message);
        Assert.NotEqual(0, LinuxFs.StatAt(uv, bad, out _));
        Assert.Equal(0, LinuxFs.StatAt(uv, lookalike, out _));
        foreach (var item in box.Items("dev-caches")) Assert.True(box.Delete(item).Success);
        Assert.NotEqual(0, LinuxFs.StatAt(uv, newline, out _));
        LinuxFs.Close(uv);
        // one line per action, whatever the name is
        var lines = File.ReadAllLines(Paths.File("deletions.log")).Where(l => l.Contains(box.Root)).ToList();
        Assert.All(lines, l => Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d \| ", l));
        Assert.Contains(lines, l => l.Contains(@"two\nlines"));
    }

    [LinuxFact]
    public void AHardLinkToADocumentSurvivesAndIsNotCounted()
    {
        using var box = new Box();
        var doc = box.Precious("~/Documents/thesis.txt");
        File.WriteAllText(doc, new string('d', 100_000));
        box.File(Cache + "/own.bin", new string('o', 8_000));
        Assert.Equal(0, TestPlace.Run("ln", doc, box.P(Cache + "/linked")));
        Assert.Equal(0, TestPlace.Run("ln", box.P(Cache + "/own.bin"), box.P(Cache + "/own-again")));

        var item = Thumbnails(box);
        Assert.InRange(item.Bytes, 8_000, 20_000);   // the document is not freed, the doubled file counts once
        var r = box.Delete(item);

        Assert.True(r.Success, r.Message);
        Assert.Equal(item.Bytes, r.Bytes);
        Assert.Equal(100_000, File.ReadAllText(doc).Length);
    }

    [LinuxFact]
    public void AGitRepositoryInsideACacheIsKept()
    {
        using var box = new Box();
        box.File("~/.cache/uv/git-v0/checkouts/abc/.git/HEAD");
        var source = box.Precious("~/.cache/uv/git-v0/checkouts/abc/src/main.py");
        box.File("~/.cache/uv/git-v0/db/bare/HEAD");
        box.Dir("~/.cache/uv/git-v0/db/bare/objects");
        box.Dir("~/.cache/uv/git-v0/db/bare/refs");
        box.File("~/.cache/uv/wheels/a.whl");

        var git = box.Item("dev-caches", "~/.cache/uv/git-v0");
        Assert.False(git.Selectable);
        Assert.Contains("git", git.Denied);
        Assert.StartsWith("refused", box.Delete(git).Message);
        Box.AssertIntact(source);
        Assert.True(box.Delete(box.Item("dev-caches", "~/.cache/uv/wheels")).Success);
    }

    [LinuxFact]
    public void ARepositoryThatAppearsWhileCleaningIsKept()
    {
        using var box = new Box();
        box.File(Cache + "/work/file");
        var item = Thumbnails(box);
        var r = box.Delete(item, beforeOpen: dir => { if (dir.EndsWith("/work")) box.File(dir + "/.git/HEAD"); });
        Assert.False(r.Success);
        Assert.Contains("git repository", r.Message);
        Assert.True(File.Exists(box.P(Cache + "/work/file")));
    }

    [LinuxFact]
    public void AProtectedFolderInsideACacheRefusesTheWholeItem()
    {
        using var box = new Box();
        var keep = box.Precious(Cache + "/keep-me/a");
        box.File(Cache + "/b.png");
        box.Settings.ProtectedFolders.Add(box.P(Cache + "/keep-me"));
        var item = Thumbnails(box);
        Assert.False(item.Selectable);
        Assert.StartsWith("refused", box.Delete(item).Message);
        Box.AssertIntact(keep);
    }

    [LinuxFact]
    public void ASymlinkedHomeWorks()
    {
        using var box = new Box();
        var doc = box.Precious("~/Documents/thesis.txt");
        box.File(Cache + "/a.png");
        box.Link("linked-home", "home");
        var env = box.MakeEnv(box.P("linked-home"));
        Assert.Equal(box.Home, env.Home);
        var ctx = new CleanContext(box.Settings, env);
        var item = Assert.Single(CleanerEngine.ScanAll(ctx, null, default).Single(c => c.Category.Id == "thumbnails").Items);
        Assert.True(item.Selectable, item.Denied);
        Assert.True(new Deleter(ctx) { DryRun = false }.Run(new[] { item }, false, null, default)[0].Success);
        Assert.False(ctx.Guard.Check(box.P("linked-home/Documents/thesis.txt")).Allowed);
        Assert.False(ctx.Guard.Check(box.P("~/Documents")).Allowed);
        Box.AssertIntact(doc);
    }

    [LinuxFact]
    public void CancelStops()
    {
        using var box = new Box();
        box.File(Cache + "/a.png");
        var item = Thumbnails(box);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => box.Deleter().Run(new[] { item }, false, null, cts.Token));
        Assert.True(File.Exists(box.P(Cache + "/a.png")));
    }
}
