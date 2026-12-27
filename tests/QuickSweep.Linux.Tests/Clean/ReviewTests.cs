using System.Security.Cryptography;
using System.Text;
using QuickSweep.Core;
using QuickSweep.Core.Cleaner;
using QuickSweep.Native;
using Xunit;

namespace QuickSweep.Linux.Tests.Clean;

/// <summary>What an independent review tried against the cleaner. Every test here failed once, or guards a claim the interface makes.</summary>
public class ReviewTests
{
    static RunningProgram Program(string name, string commandLine = "") => new(4242, LinuxFs.geteuid(), new[] { name }, commandLine);

    static List<CleanItem> Scan(Box box, LinuxEnv env, string category) =>
        CleanerEngine.ScanAll(new CleanContext(box.Settings, env), null, default).Single(c => c.Category.Id == category).Items;

    // ---- the same thing, or one put in its place ------------------------------------------------------------------------------

    [LinuxFact]
    public void ANewFolderWithTheNumberOfTheOldOneIsNotEmptied()
    {
        // ext4 hands the number of a folder that was just removed to the next one made
        using var box = new Box { DaysLater = 40 };
        box.File("tmp/work/old");
        var item = box.Item("tmp-files", "tmp/work");
        var r = box.Delete(item, beforeOpen: path =>
        {
            if (path != item.Path) return;
            Directory.Delete(path, true);
            box.Precious(path + "/thesis.txt");
        });
        Assert.False(r.Success, r.Message);
        Box.AssertIntact(item.Path + "/thesis.txt");
    }

    [LinuxFact]
    public void ANewFileWithTheNumberOfTheOldOneIsNotDeleted()
    {
        using var box = new Box { DaysLater = 40 };
        var file = box.File("tmp/notes.txt", "old");
        var item = box.Item("tmp-files", "tmp/notes.txt");
        var r = box.Delete(item, beforeOpen: path => { File.Delete(path); box.Precious(path); });
        Assert.False(r.Success, r.Message);
        Box.AssertIntact(file);
    }

    [LinuxFact]
    public void AnotherFileOfTheSameNameInTheTrashIsNotTheOneThatWasConfirmed()
    {
        using var box = new Box();
        const string trash = "~/.local/share/Trash/files";
        box.File(trash + "/report.odt", "an old draft");
        var item = box.Item("trash", trash + "/report.odt");
        // while the list is on the screen the draft is taken back, and another file of that name is thrown away by mistake
        File.Move(item.Path, box.P("~/report-restored.odt"));
        box.Precious(trash + "/report.odt");
        var r = box.Delete(item);
        Assert.False(r.Success, r.Message);
        Box.AssertIntact(item.Path);
    }

    // ---- repositories -------------------------------------------------------------------------------------------------------

    [LinuxTheory]
    [InlineData("dev-caches", "~/.cache/uv")]
    [InlineData("java-caches", "~/.m2/repository")]
    [InlineData("java-caches", "~/.gradle/caches")]
    [InlineData("tmp-files", "tmp")]
    public void ACacheRootThatIsAGitCheckoutKeepsEverythingInIt(string category, string root)
    {
        using var box = new Box { DaysLater = 200 };
        box.File(root + "/.git/HEAD", "ref: refs/heads/main");
        var source = box.Precious(root + "/src/main.rs");
        Assert.DoesNotContain(box.Items(category), i => i.Selectable);
        Assert.False(box.Delete(box.Hand(category, root + "/src")).Success);
        Box.AssertIntact(source);
    }

    [LinuxFact]
    public void ACacheHomeThatIsAGitCheckoutKeepsEverythingInIt()
    {
        using var box = new Box();
        box.File("~/projects/tool/.git/HEAD", "ref: refs/heads/main");
        var source = box.Precious("~/projects/tool/pip/main.py");
        box.File("~/projects/tool/spotify/Browser/Cache/x");
        var env = box.MakeEnv(box.Home, n => n == "XDG_CACHE_HOME" ? box.P("~/projects/tool") : null);
        foreach (var r in CleanerEngine.ScanAll(new CleanContext(box.Settings, env), null, default)) Assert.DoesNotContain(r.Items, i => i.Selectable);
        Box.AssertIntact(source);
    }

    // ---- what the user protects ------------------------------------------------------------------------------------------------

    [LinuxTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AProtectedFileInsideAnItemIsProtectedToo(bool pattern)
    {
        using var box = new Box();
        var key = box.Precious("~/projects/a/build/release.keystore");
        box.File("~/projects/a/build/out.o");
        box.Settings.ExtraScanFolders.Add(new ScanFolder { Pattern = "~/projects/*/build" });
        box.Settings.ProtectedFolders.Add(pattern ? "~/projects/**/*.keystore" : "~/projects/a/build/release.keystore");
        // the settings page accepts the line, so it has to mean something
        Assert.Null(PathGuard.CheckUserPattern(box.Settings.ProtectedFolders[0], box.Env, true).Error);
        var item = box.Item("extra-folders", "~/projects/a/build");
        Assert.False(item.Selectable);
        Assert.False(box.Delete(item).Success);
        Box.AssertIntact(key);
    }

    [LinuxFact]
    public void AProtectedLineThatGoesThroughALinkCountsForTheRealPlace()
    {
        using var box = new Box();
        var keep = box.Precious("outside/bigdisk/work/alpha/keep/build/a");
        box.Link("~/work", "outside/bigdisk/work");
        box.Settings.ProtectedFolders.Add("~/work/*/keep");
        box.Settings.ExtraScanFolders.Add(new ScanFolder { Pattern = box.Outside + "/bigdisk/work/*/*/build" });
        var item = box.Item("extra-folders", "outside/bigdisk/work/alpha/keep/build");
        Assert.False(item.Selectable);
        Assert.False(box.Delete(item).Success);
        Box.AssertIntact(keep);
    }

    [LinuxTheory]
    [InlineData("~/.config/*")]
    [InlineData("~/.local/share/*")]
    [InlineData("~/.var/app/*")]
    [InlineData("~/snap/*")]
    [InlineData("~/.*/app")]
    public void AnExtraFolderPatternDoesNotOpenSettingsAndData(string pattern)
    {
        using var box = new Box();
        var keep = new[] { "~/.config/app/a", "~/.local/share/app/a", "~/.var/app/org.x.Y/data/a", "~/snap/app/common/a" }.Select(box.Precious).ToList();
        box.Settings.ExtraScanFolders.Add(new ScanFolder { Pattern = pattern });
        Assert.DoesNotContain(box.Items("extra-folders"), i => i.Selectable);
        foreach (var k in keep) Assert.False(box.Delete(box.Hand("extra-folders", LinuxEnv.ParentOf(k))).Success);
        foreach (var k in keep) Box.AssertIntact(k);
    }

    // ---- strange homes and variables ----------------------------------------------------------------------------------------

    [LinuxFact]
    public void AHomeThatIsTheTemporaryFolderIsNotTemporary()
    {
        using var box = new Box { DaysLater = 60 };
        var mine = box.Precious("tmp/projects/thesis.txt");
        var env = box.MakeEnv(box.Tmp);
        Assert.DoesNotContain(Scan(box, env, "tmp-files"), i => i.Selectable);
        // a home further down protects itself, whatever else is in /tmp
        box.Precious("tmp/me/home/projects/thesis.txt");
        var below = box.MakeEnv(box.Tmp + "/me/home");
        Assert.DoesNotContain(Scan(box, below, "tmp-files"), i => i.Selectable && i.Path == box.Tmp + "/me");
        Box.AssertIntact(mine);
    }

    [LinuxTheory]
    [InlineData("XDG_CACHE_HOME", "~/.local")]
    [InlineData("XDG_CACHE_HOME", "~/.local/share")]
    [InlineData("XDG_CACHE_HOME", "~/.config")]
    [InlineData("XDG_CACHE_HOME", "~/Documents")]
    [InlineData("XDG_CACHE_HOME", "~")]
    [InlineData("XDG_CACHE_HOME", "/")]
    [InlineData("XDG_CACHE_HOME", "~/../home/.")]
    [InlineData("XDG_STATE_HOME", "~/.local")]
    [InlineData("XDG_STATE_HOME", "~/.local/share")]
    [InlineData("XDG_STATE_HOME", "~/.config")]
    [InlineData("XDG_STATE_HOME", "~/Documents")]
    public void AVariableThatPointsAtTheUsersOwnFilesOffersNoneOfThem(string name, string value)
    {
        using var box = new Box();
        var keep = new[]
        {
            "~/.local/share/chat/logs/friend.log", "~/.config/chat/logs/friend.log", "~/Documents/lab/run-12.log", "~/lab/run-12.log",
            "~/.local/share/pip/a", "~/.config/yarn/config", "~/Documents/thumbnails/a", "~/spotify/Data/a",
        }.Select(p => { var f = box.Precious(p); Box.Touch(f, -100); return f; }).ToList();
        var env = box.MakeEnv(box.Home, n => n == name ? (value.StartsWith('~') ? box.Home + value[1..] : value) : null);
        var ctx = new CleanContext(box.Settings, env);
        var offered = CleanerEngine.ScanAll(ctx, null, default).SelectMany(r => r.Items).Where(i => i.Selectable && !i.Path.StartsWith(box.Tmp)).Select(i => i.Path).ToList();
        Assert.Empty(offered);
        foreach (var k in keep) Box.AssertIntact(k);
    }

    // ---- things in cache folders that are not caches ------------------------------------------------------------------------

    [LinuxFact]
    public void TheGoBuildCacheIsKeptWhenItHoldsFuzzingResults()
    {
        // "go clean -cache" keeps them too: they are found by hours of fuzzing, not rebuilt
        using var box = new Box();
        box.File("~/.cache/go-build/00/a-d", "object");
        Assert.True(box.Offered("dev-caches", "~/.cache/go-build"));
        var corpus = box.Precious("~/.cache/go-build/fuzz/example.org/parser/FuzzParse/abc");
        Assert.False(box.Offered("dev-caches", "~/.cache/go-build"));
        Assert.False(box.Delete(box.Hand("dev-caches", "~/.cache/go-build")).Success);
        Box.AssertIntact(corpus);
    }

    [LinuxFact]
    public void APnpmStoreThatProjectsLinkIntoIsKept()
    {
        // with the global virtual store node_modules holds symbolic links to <store>/links: without it the projects do not start
        using var box = new Box();
        box.File("~/.local/share/pnpm/store/v10/files/00/a", "blob");
        Assert.True(box.Offered("dev-caches", "~/.local/share/pnpm/store"));
        var linked = box.Precious("~/.local/share/pnpm/store/v10/links/left-pad/1.3.0/abc/node_modules/left-pad/index.js");
        Assert.False(box.Offered("dev-caches", "~/.local/share/pnpm/store"));
        Assert.False(box.Delete(box.Hand("dev-caches", "~/.local/share/pnpm/store")).Success);
        Box.AssertIntact(linked);
    }

    [LinuxTheory]
    [InlineData("link-mode = \"symlink\"\n", null)]
    [InlineData("[pip]\nlink-mode='symlink'\n", null)]
    [InlineData(null, "symlink")]
    public void TheUvCacheIsKeptWhenEnvironmentsLinkIntoIt(string? file, string? variable)
    {
        // the uv documentation: clearing the cache then breaks every installed package
        using var box = new Box();
        box.File("~/.cache/uv/archive-v0/abc/numpy/__init__.py");
        Assert.True(box.Offered("dev-caches", "~/.cache/uv/archive-v0"));
        if (file != null) box.File("~/.config/uv/uv.toml", file);
        var env = box.MakeEnv(box.Home, n => n == "UV_LINK_MODE" ? variable : null);
        Assert.DoesNotContain(Scan(box, env, "dev-caches"), i => i.Selectable);
    }

    [LinuxFact]
    public void TheLockAndTheMarkOfACacheFolderStay()
    {
        // uv: "the directory and its lock file remain so that other uv processes can safely share the cache"
        using var box = new Box { DaysLater = 200 };
        foreach (var f in new[] { "~/.cache/uv/.lock", "~/.cache/uv/CACHEDIR.TAG", "~/.cache/uv/.gitignore", "~/.gradle/caches/CACHEDIR.TAG" })
        {
            box.File(f);
            Assert.Empty(box.Items(f.Contains("uv") ? "dev-caches" : "java-caches"));
            Assert.False(box.Delete(box.Hand(f.Contains("uv") ? "dev-caches" : "java-caches", f)).Success);
        }
    }

    [LinuxTheory]
    [InlineData("~/.cache/uv/environments-v2", "~/.cache/uv/environments-v2/tool-1/bin/python")]
    [InlineData("~/.npm/_npx", "~/.npm/_npx/ab12/node_modules/.bin/server")]
    public void ADeveloperCacheAProgramRunsFromIsLeftAlone(string item, string program)
    {
        // "uvx tool" and "npx tool" run the tool from inside the cache
        using var box = new Box();
        var exe = box.File(program, "");
        File.Copy("/usr/bin/sleep", exe, true);
        File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.UserWrite);
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "30") { UseShellExecute = false })!;
        try
        {
            Assert.False(box.Offered("dev-caches", item));
            Assert.False(box.Delete(box.Hand("dev-caches", item)).Success);
            Assert.True(File.Exists(exe));
        }
        finally { p.Kill(); p.WaitForExit(); }
        Assert.True(box.Offered("dev-caches", item));
    }

    [LinuxFact]
    public void AMavenLibraryThatWasReadLatelyIsNotUnused()
    {
        using var box = new Box { DaysLater = 100 };
        var jar = box.File("~/.m2/repository/org/a.jar");
        // downloaded long ago, read by yesterday's build
        File.SetLastAccessTimeUtc(jar, DateTime.UtcNow.AddDays(99));
        Assert.Empty(box.Items("java-caches"));
    }

    [LinuxTheory]
    [InlineData("LATEST.LOG", "schema.DAT")]            // Mnesia: the transactions since the last dump
    [InlineData("notes.log", "notes.script")]           // HSQLDB: the changes since the last checkpoint
    public void JournalsOfOtherDatabasesAreNotLogs(string log, string sibling)
    {
        using var box = new Box();
        var journal = box.Precious("~/.local/state/app/db/" + log);
        Box.Touch(journal, -100);
        box.File("~/.local/state/app/db/" + sibling);
        Assert.Empty(box.Items("old-logs"));
        Assert.False(box.Delete(box.Hand("old-logs", journal)).Success);
        Box.AssertIntact(journal);
    }

    [LinuxFact]
    public void ServiceWorkerStorageIsNotOffered()
    {
        using var box = new Box();
        foreach (var root in new[] { "~/.config/Slack", "~/.config/discord", "~/.config/Code", "~/.var/app/com.slack.Slack/config/Slack", "~/.cache/google-chrome/Default" })
            box.Precious(root + "/Service Worker/CacheStorage/x");
        Assert.Empty(box.Scan().SelectMany(r => r.Items));
    }

    // ---- no space, two at once ------------------------------------------------------------------------------------------------

    [SudoFact, Trait("Needs", "Sudo")]
    public void AFullDriveLosesNothingOnTheWayToTheTrash()
    {
        using var box = new Box();
        box.Dir("outside/small");
        box.MountTmpfs("outside/small");
        var home = box.P("outside/small/home");
        var env = box.MakeEnv(home);
        Directory.CreateDirectory(home);
        env = box.MakeEnv(home);
        box.Settings.ExtraScanFolders.Add(new ScanFolder { Pattern = "~/projects/*/build" });
        for (int i = 0; i < 20; i++) box.File($"{home}/projects/p{i}/build/out", "build " + i);
        var before = Listing.Of(home);
        Assert.NotEqual(0, TestPlace.Run("dd", "if=/dev/zero", "of=" + home + "/filler", "bs=4096"));

        var ctx = new CleanContext(box.Settings, env);
        var items = CleanerEngine.ScanAll(ctx, null, default).Single(r => r.Category.Id == "extra-folders").Items;
        Assert.Equal(20, items.Count);
        var results = new Deleter(ctx) { DryRun = false }.Run(items, false, null, default);
        Assert.Contains(results, r => !r.Success);
        File.Delete(home + "/filler");
        Assert.Equal(before.Files.Values.Order(), Listing.Of(home).Files.Where(f => !f.Key.EndsWith(".trashinfo")).Select(f => f.Value).Order());
        foreach (var r in results) Assert.NotEqual(r.Success, Directory.Exists(r.Path));
    }

    /// <summary>A btrfs of its own in a loop device: subvolumes and snapshots have no mount of their own, only another device number.</summary>
    [SudoFact, Trait("Needs", "Sudo")]
    public void BtrfsSubvolumesInsideAnItemAreNotEmptied()
    {
        if (!File.Exists("/usr/bin/mkfs.btrfs") && !File.Exists("/usr/sbin/mkfs.btrfs")) return;
        using var box = new Box();
        var image = box.Root + "/btrfs.img";
        Assert.Equal(0, TestPlace.Run("truncate", "-s", "300M", image));
        Assert.Equal(0, TestPlace.Run("mkfs.btrfs", "-q", image));
        var disk = box.Dir("outside/btrfs");
        Assert.Equal(0, TestPlace.Run("sudo", "-n", "mount", "-o", "loop", image, disk));
        try
        {
            Assert.Equal(0, TestPlace.Run("sudo", "-n", "chown", LinuxFs.geteuid().ToString(), disk));
            var home = disk + "/home";
            Assert.Equal(0, TestPlace.Run("btrfs", "subvolume", "create", home));
            box.File(home + "/.cache/thumbnails/a", "cached");
            Assert.Equal(0, TestPlace.Run("btrfs", "subvolume", "create", home + "/.cache/thumbnails/work"));
            var work = box.Precious(home + "/.cache/thumbnails/work/thesis.txt");
            Assert.Equal(0, TestPlace.Run("btrfs", "subvolume", "snapshot", home + "/.cache/thumbnails/work", home + "/.cache/thumbnails/snap"));
            var env = box.MakeEnv(home);
            var ctx = new CleanContext(box.Settings, env);
            var item = Assert.Single(CleanerEngine.ScanAll(ctx, null, default).Single(r => r.Category.Id == "thumbnails").Items);
            var r = new Deleter(ctx) { DryRun = false }.Run(new[] { item }, false, null, default)[0];
            Assert.False(r.Success, r.Message);
            Box.AssertIntact(work);
            Box.AssertIntact(home + "/.cache/thumbnails/snap/thesis.txt");
            Assert.False(File.Exists(home + "/.cache/thumbnails/a"));
        }
        finally { TestPlace.Run("sudo", "-n", "umount", disk); }
    }

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
    static extern int renameat2(int fromDir, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string from,
        int toDir, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string to, uint flags);

    /// <summary>
    /// No hook here: other threads exchange cache folders for links to the documents as fast as the kernel can. (With "no link" and "the
    /// same folder" taken out of the deleter this test fails, so it does reach the gap between looking and opening.)
    /// </summary>
    [LinuxFact]
    public void SwappingFoldersForLinksAsFastAsPossibleNeverReachesTheDocuments()
    {
        using var box = new Box();
        for (int i = 0; i < 40; i++) box.Precious($"~/Documents/d{i % 5}/{i}.txt");
        var documents = box.P("~/Documents");
        var cache = box.Dir("~/.cache/thumbnails");
        bool stop = false;
        long swaps = 0;
        void Swap(int slot)
        {
            string inside = $"{cache}/s{slot}", other = $"{box.Outside}/o{slot}";
            while (!Volatile.Read(ref stop))
            {
                try
                {
                    foreach (var old in new[] { inside, other })
                        if (new FileInfo(old).LinkTarget != null) File.Delete(old); else if (Directory.Exists(old)) Directory.Delete(old, true);
                    for (int i = 0; i < 5; i++) { Directory.CreateDirectory($"{inside}/d{i}"); File.WriteAllText($"{inside}/d{i}/{i}.txt", "cached"); }
                    File.CreateSymbolicLink(other, documents);
                }
                catch (IOException) { continue; }
                while (!Volatile.Read(ref stop) && renameat2(LinuxFs.AT_FDCWD, inside, LinuxFs.AT_FDCWD, other, 2 /* RENAME_EXCHANGE */) == 0) Interlocked.Increment(ref swaps);
            }
        }
        var swappers = Enumerable.Range(0, 3).Select(i => Task.Factory.StartNew(() => Swap(i), TaskCreationOptions.LongRunning)).ToArray();
        var deleter = box.Deleter();
        var until = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < until) deleter.Run(new[] { box.Hand("thumbnails", cache) }, false, null, default);
        Volatile.Write(ref stop, true);
        Task.WaitAll(swappers);
        Assert.True(swaps > 1000, $"only {swaps} swaps");
        for (int i = 0; i < 40; i++) Box.AssertIntact(box.P($"~/Documents/d{i % 5}/{i}.txt"));
    }

    [LinuxTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void NoLeftoversWhileTheFlatpakFolderOfTheSystemIsNotThere(bool link)
    {
        // /var/lib/flatpak on a second drive that is not mounted: every app installed there would look removed
        using var box = new Box { DaysLater = 60 };
        box.File("~/.var/app/org.example.OnTheOtherDrive/data/save");
        box.Dir("~/.local/share/flatpak/app/org.example.Mine");
        if (link) box.Link("system/var/lib/flatpak", "outside/not-mounted"); else box.Dir("system/var/lib/flatpak");
        Assert.Empty(box.Items("flatpak-leftovers"));
        Assert.False(box.Delete(box.Hand("flatpak-leftovers", "~/.var/app/org.example.OnTheOtherDrive")).Success);
    }

    [LinuxFact]
    public void TwoRunsAtOnceLoseNothingElse()
    {
        using var box = new Box { DaysLater = 40 };
        box.Settings.ExtraScanFolders.Add(new ScanFolder { Pattern = "~/projects/*/build" });
        for (int i = 0; i < 60; i++) { box.File($"~/projects/p{i}/build/out", "build " + i); box.Precious($"~/projects/p{i}/src/main.c"); }
        for (int i = 0; i < 300; i++) box.File($"~/.cache/thumbnails/{i % 7}/{i}");
        var items = box.Scan().Where(r => r.Category.Id is "extra-folders" or "thumbnails").SelectMany(r => r.Items).ToList();
        var runs = Enumerable.Range(0, 4).Select(n => Task.Run(() => box.Deleter().Run(items, n == 3, null, default))).ToArray();
        Task.WaitAll(runs);
        var trash = Listing.Of(box.P("~/.local/share/Trash/files")).Files;
        Assert.Equal(Enumerable.Range(0, 60).Select(i => Listing.Sum(Encoding.UTF8.GetBytes("build " + i))).Order(), trash.Where(f => f.Key.EndsWith("/out")).Select(f => f.Value).Order());
        for (int i = 0; i < 60; i++) Box.AssertIntact(box.P($"~/projects/p{i}/src/main.c"));
        // a record for everything in the trash, and nothing in the trash without one
        var names = Directory.EnumerateFileSystemEntries(box.P("~/.local/share/Trash/files")).Select(p => Path.GetFileName(p)).Order();
        Assert.Equal(names, Directory.EnumerateFiles(box.P("~/.local/share/Trash/info")).Select(p => Path.GetFileNameWithoutExtension(p)).Order());
    }
}

/// <summary>Every name below a folder, and the checksum of every file. Works on names that are not text and follows no link.</summary>
internal sealed class Listing
{
    public readonly SortedDictionary<string, string> Files = new(StringComparer.Ordinal), Folders = new(StringComparer.Ordinal);

    public static string Sum(byte[] data) => Convert.ToHexString(SHA256.HashData(data))[..16];

    public static Listing Of(string root)
    {
        var l = new Listing();
        l.Add(root);
        return l;
    }

    void Add(string dir)
    {
        foreach (var name in LinuxFs.ListNames(dir))
        {
            var path = LinuxEnv.Join(dir, name);
            Assert.Equal(0, LinuxFs.LStat(path, out var st));
            if (st.IsLink) Files[path] = "link to " + LinuxFs.ReadLink(path);
            else if (st.IsDir) { Folders[path] = $"{st.Mode:x}"; Add(path); }
            else if (st.IsSpecial) Files[path] = $"special {st.Type:x}";
            else
            {
                int fd = LinuxFs.Open(path, LinuxFs.O_RDONLY | LinuxFs.O_NOFOLLOW);
                var buf = new byte[st.Size + 1];
                int n = LinuxFs.Read(fd, buf);
                LinuxFs.Close(fd);
                Files[path] = Sum(buf[..n]);
            }
        }
    }
}
