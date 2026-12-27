using QuickSweep.Core;
using QuickSweep.Core.Cleaner;
using QuickSweep.Native;
using Xunit;

namespace QuickSweep.Linux.Tests.Clean;

/// <summary>What the scan offers, and what it must never offer.</summary>
public class CategoryTests
{
    static RunningProgram Program(string name, string commandLine = "") => new(4242, LinuxFs.geteuid(), new[] { name }, commandLine);

    static void Age(string path, int days) => Box.Touch(path, -days);

    [LinuxFact]
    public void EveryCategoryExplainsItself()
    {
        foreach (var c in Categories.All())
        {
            foreach (var text in new[] { c.Id, c.Title, c.Group, c.What, c.WhySafe, c.Regen }) Assert.False(string.IsNullOrWhiteSpace(text), c.Id);
            Assert.Equal(c.ManagedByWindows, c.Command.Length > 0);
        }
        Assert.Equal(Categories.All().Count, Categories.All().Select(c => c.Id).Distinct().Count());
    }

    [LinuxFact]
    public void BrowserCachesButNeverProfiles()
    {
        using var box = new Box();
        var caches = new[]
        {
            "~/.cache/mozilla/firefox/abc.default/cache2",
            "~/.cache/chromium/Default/Cache",
            "~/.cache/google-chrome/Profile 1/Code Cache",
            "~/.cache/BraveSoftware/Brave-Browser/Default/Cache",
            "~/.var/app/org.mozilla.firefox/cache/mozilla/firefox/x.default/cache2",
            "~/.var/app/com.google.Chrome/cache/google-chrome/Default/Cache",
            "~/snap/firefox/common/.cache/mozilla/firefox/y.default/cache2",
            "~/snap/chromium/common/.cache/chromium/Default/Cache",
        };
        foreach (var c in caches) box.File(c + "/f", "cached");
        var secrets = new[]
        {
            box.Precious("~/.mozilla/firefox/abc.default/logins.json"),
            box.Precious("~/.config/chromium/Default/Cookies"),
            box.Precious("~/.var/app/org.mozilla.firefox/.mozilla/firefox/x.default/key4.db"),
            box.Precious("~/snap/firefox/common/.mozilla/firefox/y.default/places.sqlite"),
            box.Precious("~/snap/chromium/common/chromium/Default/Login Data"),
            box.Precious("~/.cache/chromium/Default/Storage/keep"),
        };

        var items = box.Items("browser-cache");
        Assert.Equal(caches.Select(box.P).Order(), items.Select(i => i.Path).Order());
        Assert.All(items, i => Assert.True(i.Selectable, i.Display + ": " + i.Denied));
        var results = box.Deleter().Run(items, false, null, default);
        Assert.All(results, r => Assert.True(r.Success, r.Path + ": " + r.Message));
        foreach (var s in secrets) Box.AssertIntact(s);
        foreach (var c in caches) Assert.True(Directory.Exists(box.P(c)));
    }

    [LinuxFact]
    public void ARunningBrowserIsLeftAlone()
    {
        using var box = new Box();
        var f = box.File("~/.cache/mozilla/firefox/p/cache2/f");
        var other = box.File("~/.cache/chromium/Default/Cache/f");
        var before = box.Item("browser-cache", "~/.cache/mozilla/firefox/p/cache2");
        Assert.True(before.Selectable);

        box.Programs.Add(Program("firefox"));   // started after the scan
        var during = box.Item("browser-cache", "~/.cache/mozilla/firefox/p/cache2");
        Assert.False(during.Selectable);
        Assert.Contains("Firefox is running", during.Denied);
        var r = box.Delete(before);
        Assert.StartsWith("refused", r.Message);
        Assert.True(File.Exists(f));
        Assert.True(box.Item("browser-cache", "~/.cache/chromium/Default/Cache").Selectable);
        box.Programs.Add(Program("chrome"));
        Assert.False(box.Item("browser-cache", "~/.cache/chromium/Default/Cache").Selectable);
        Assert.True(File.Exists(other));
    }

    [LinuxFact]
    public void TheRealProgramListFindsARunningProgram()
    {
        using var box = new Box();
        var fake = box.P("outside/firefox");
        // copied by cp, not File.Copy: a test that starts a process on another thread would inherit the open file, and starting it then fails with "Text file busy"
        using (var copy = System.Diagnostics.Process.Start("cp", new[] { "/usr/bin/sleep", fake })) copy.WaitForExit();
        File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.UserWrite);
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fake, "30") { UseShellExecute = false })!;
        try
        {
            var env = box.MakeEnv(box.Home);
            env.Programs = LinuxEnv.ReadPrograms;
            var ctx = new CleanContext(box.Settings, env);
            box.File("~/.cache/mozilla/firefox/p/cache2/f");
            var item = Assert.Single(CleanerEngine.ScanAll(ctx, null, default).Single(c => c.Category.Id == "browser-cache").Items);
            Assert.Contains("Firefox is running", item.Denied);
        }
        finally { p.Kill(); p.WaitForExit(); }
    }

    [LinuxFact]
    public void DeveloperCachesButNeverProgramsOrLogins()
    {
        using var box = new Box();
        var caches = new[]
        {
            "~/.cache/pip", "~/.cache/uv/wheels-v5", "~/.npm/_cacache", "~/.cache/yarn", "~/.local/share/pnpm/store",
            "~/.cargo/registry/cache", "~/.cargo/registry/src", "~/.cache/go-build",
        };
        foreach (var c in caches) box.File(c + "/f", "cached");
        var keep = new[]
        {
            box.Precious("~/.cargo/bin/tool"), box.Precious("~/.cargo/credentials.toml"), box.Precious("~/.npmrc"),
            box.Precious("~/.local/share/pnpm/global/pkg"), box.Precious("~/go/bin/tool"),
        };
        var items = box.Items("dev-caches");
        Assert.Equal(caches.Select(box.P).Order(), items.Select(i => i.Path).Order());
        Assert.All(box.Deleter().Run(items, false, null, default), r => Assert.True(r.Success, r.Path + ": " + r.Message));
        foreach (var k in keep) Box.AssertIntact(k);
    }

    [LinuxFact]
    public void AppCachesInsideSettingsFoldersButNeverTheSettings()
    {
        using var box = new Box();
        var cache = box.File("~/.config/discord/Cache/f_1", "cached");
        box.File("~/.config/Code/CachedData/x", "cached");
        box.File("~/.cache/spotify/Browser/Cache/y", "cached");
        box.File("~/.var/app/com.slack.Slack/config/Slack/Code Cache/z", "cached");
        var settings = box.Precious("~/.config/discord/Local Storage/leveldb/000003.log");
        var user = box.Precious("~/.config/Code/User/settings.json");
        var songs = box.Precious("~/.cache/spotify/Storage/ab/song.file");
        box.Precious("~/.cache/spotify/Data/ab/song.file");

        var items = box.Items("app-caches");
        Assert.Equal(4, items.Count);
        Assert.All(items, i => Assert.True(i.Selectable, i.Display + ": " + i.Denied));
        box.Programs.Add(Program("Discord"));
        Assert.StartsWith("refused", box.Delete(box.Item("app-caches", "~/.config/discord/Cache")).Message);
        Assert.True(File.Exists(cache));
        box.Programs.RemoveAt(box.Programs.Count - 1);

        Assert.All(box.Deleter().Run(items, false, null, default), r => Assert.True(r.Success, r.Path + ": " + r.Message));
        Box.AssertIntact(settings);
        Box.AssertIntact(user);
        Box.AssertIntact(songs);
    }

    [LinuxFact]
    public void ShaderCachesAndSteamOnlyWhileItIsClosed()
    {
        using var box = new Box();
        box.File("~/.cache/mesa_shader_cache/ab/1");
        box.File("~/.cache/nvidia/GLCache/x");
        box.File("~/.cache/radv_builtin_shaders64");
        box.File("~/.local/share/Steam/steamapps/shadercache/620/foz");
        var save = box.Precious("~/.local/share/Steam/userdata/save.dat");
        Assert.Equal(4, box.Items("shader-caches").Count);
        box.Programs.Add(Program("steam"));
        Assert.False(box.Item("shader-caches", "~/.local/share/Steam/steamapps/shadercache/620").Selectable);
        box.Programs.RemoveAt(box.Programs.Count - 1);
        Assert.All(box.Deleter().Run(box.Items("shader-caches"), false, null, default), r => Assert.True(r.Success, r.Path + ": " + r.Message));
        Box.AssertIntact(save);
        Assert.False(File.Exists(box.P("~/.cache/radv_builtin_shaders64")));
    }

    [LinuxFact]
    public void OnlyOldUnusedPlainTemporaryFiles()
    {
        using var box = new Box { DaysLater = 40 };
        var old = box.File("tmp/old-thing/file");
        box.File("vartmp/old-file");
        var fresh = box.File("tmp/fresh");
        Box.Touch(fresh, 39);
        var held = box.File("tmp/held/file");
        var socketDir = box.Dir("tmp/with-pipe");
        box.Pipe(socketDir + "/p");
        box.File("tmp/systemd-private-abc/x");
        box.File("tmp/.X11-unix/x");
        box.File("tmp/snap-private-tmp/x");
        box.File("tmp/repo/.git/HEAD");

        using var open = new FileStream(held, FileMode.Open);
        var items = box.Items("tmp-files");

        Assert.Equal(new[] { box.P("tmp/old-thing"), box.P("vartmp/old-file") }.Order(), items.Where(i => i.Selectable).Select(i => i.Path).Order());
        Assert.DoesNotContain(items, i => i.Path.Contains("fresh") || i.Path.Contains("held") || i.Path.Contains("pipe") || i.Path.Contains("private") || i.Path.Contains("X11"));
        Assert.Contains("git", items.Single(i => i.Path == box.P("tmp/repo")).Denied);
        // asked again at deletion time
        Assert.StartsWith("refused", box.Delete(box.Hand("tmp-files", "tmp/held")).Message);
        Assert.StartsWith("refused", box.Delete(box.Hand("tmp-files", "tmp/fresh")).Message);
        Assert.StartsWith("refused", box.Delete(box.Hand("tmp-files", "tmp/systemd-private-abc")).Message);
        Assert.StartsWith("refused", box.Delete(box.Hand("tmp-files", "tmp")).Message);
        var r = box.Delete(items.Single(i => i.Path == box.P("tmp/old-thing")));
        Assert.True(r.Success, r.Message);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(held));
        Assert.True(Directory.Exists(box.Tmp));
    }

    [LinuxFact]
    public void VarTmpWaitsLongerThanTmp()
    {
        using var box = new Box { DaysLater = 10 };
        box.File("tmp/a");
        box.File("vartmp/b");
        Assert.Equal(box.P("tmp/a"), Assert.Single(box.Items("tmp-files")).Path);
        box.DaysLater = 31;
        Assert.Equal(2, box.Items("tmp-files").Count);
    }

    [LinuxFact]
    public void OldLogsButNeverDatabaseJournals()
    {
        using var box = new Box();
        var old = new[] { "~/.cache/app/app.log", "~/.cache/app/app.log.1", "~/.local/state/tool/debug.log.gz" };
        foreach (var f in old) Age(box.File(f, "line"), 30);
        var keep = new[]
        {
            "~/.cache/app/recent.log", "~/.cache/app/000003.log", "~/.cache/app/data.db", "~/.cache/app/notes.txt",
            "~/.cache/ldb/store.log", "~/.cache/ldb/CURRENT", "~/.local/state/quicksweep/quicksweep.log", "~/.local/share/app/x.log",
        };
        foreach (var f in keep) Age(box.File(f, "line"), 30);
        Age(box.P("~/.cache/app/recent.log"), 2);

        var items = box.Items("old-logs");
        Assert.Equal(old.Select(box.P).Order(), items.Select(i => i.Path).Order());
        Assert.All(box.Deleter().Run(items, false, null, default), r => Assert.True(r.Success, r.Path + ": " + r.Message));
        Assert.All(keep, f => Assert.True(File.Exists(box.P(f)), f));
        Assert.False(Categories.LooksLikeLog("000123.log"));
        Assert.True(Categories.LooksLikeLog("server-2.log"));
    }

    [LinuxFact]
    public void GradleAndMavenOnlyWhatIsOld()
    {
        using var box = new Box { DaysLater = 100 };
        box.File("~/.gradle/caches/modules-2/a.jar");
        box.File("~/.m2/repository/org/a.jar");
        var fresh = box.File("~/.gradle/caches/8.9/b.jar");
        foreach (var p in new[] { fresh, box.P("~/.gradle/caches/8.9") }) Box.Touch(p, 99);
        var items = box.Items("java-caches");
        Assert.Equal(new[] { box.P("~/.gradle/caches/modules-2"), box.P("~/.m2/repository/org") }.Order(), items.Select(i => i.Path).Order());
        Assert.Equal(DeleteMode.Recycle, items.Single(i => i.Path.Contains(".m2")).Mode);
        Assert.Equal(DeleteMode.Permanent, items.Single(i => i.Path.Contains(".gradle")).Mode);
        box.Programs.Add(Program("java", "java org.gradle.launcher.daemon.bootstrap.GradleDaemon 8.9"));
        Assert.False(box.Item("java-caches", "~/.gradle/caches/modules-2").Selectable);
    }

    [LinuxFact]
    public void OnlyLeftoversOfRemovedFlatpakApps()
    {
        using var box = new Box { DaysLater = 60 };
        box.Dir("system/var/lib/flatpak/app/org.example.Installed");
        box.Dir("~/.local/share/flatpak/app/org.example.UserInstalled");
        foreach (var id in new[] { "org.example.Gone", "org.example.Installed", "org.example.UserInstalled", "org.mozilla.firefox", "org.keepassxc.KeePassXC", "org.example.Secrets" })
            box.File($"~/.var/app/{id}/config/settings.ini", "x");
        box.File("~/.var/app/org.example.Hidden/data/profile/logins.json", "x");
        var cache = box.File("~/.var/app/org.example.Installed/data/save", "x");

        var item = Assert.Single(box.Items("flatpak-leftovers"));
        Assert.Equal(box.P("~/.var/app/org.example.Gone"), item.Path);
        Assert.Equal(DeleteMode.Recycle, item.Mode);
        Assert.True(Categories.All().Single(c => c.Id == "flatpak-leftovers").AskFirst);
        Assert.StartsWith("refused", box.Delete(box.Hand("flatpak-leftovers", "~/.var/app/org.example.Installed")).Message);
        var r = box.Delete(item);
        Assert.True(r.Success, r.Message);
        Assert.True(File.Exists(box.P("~/.local/share/Trash/files/org.example.Gone/config/settings.ini")));
        Assert.True(File.Exists(cache));
    }

    [LinuxFact]
    public void NoLeftoversWhenItCannotBeToldWhatIsInstalled()
    {
        using var box = new Box { DaysLater = 60 };
        box.File("~/.var/app/org.example.Gone/config/a", "x");
        Assert.Empty(box.Items("flatpak-leftovers"));                                  // no flatpak at all
        box.Dir("system/var/lib/flatpak/app");
        Assert.Single(box.Items("flatpak-leftovers"));
        box.File("system/etc/flatpak/installations.d/extra.conf", "[Installation \"extra\"]\nPath=/not/mounted\n");
        Assert.Empty(box.Items("flatpak-leftovers"));
        File.Delete(box.P("system/etc/flatpak/installations.d/extra.conf"));
        // an installation moved with FLATPAK_USER_DIR counts, and so does what is in it
        box.Dir("outside/flatpak/app/org.example.Gone");
        var env = box.MakeEnv(box.Home, n => n == "FLATPAK_USER_DIR" ? box.P("outside/flatpak") : null);
        var found = CleanerEngine.ScanAll(new CleanContext(box.Settings, env), null, default);
        Assert.Empty(found.Single(r => r.Category.Id == "flatpak-leftovers").Items);
    }

    [LinuxFact]
    public void ExtraFoldersAreYoursAndGoToTheTrash()
    {
        using var box = new Box { DaysLater = 30 };
        box.File("~/projects/a/build/out.bin", "x");
        box.File("~/projects/b/build/out.bin", "x");
        box.File("~/projects/.hidden/build/out.bin", "x");
        var doc = box.Precious("~/Documents/c/build/thesis.txt");
        box.Link("~/projects/linked", "~/Documents/c");
        box.Settings.ExtraScanFolders.Add(new ScanFolder { Pattern = "~/projects/*/build", Label = "Build output" });
        box.Settings.ExtraScanFolders.Add(new ScanFolder { Pattern = "~/Documents/*/build" });
        box.Settings.ExtraScanFolders.Add(new ScanFolder { Pattern = "~/*" });

        var items = box.Items("extra-folders");
        var ok = items.Where(i => i.Selectable).Select(i => i.Path).Order().ToList();
        Assert.Contains(box.P("~/projects/a/build"), ok);
        Assert.Contains(box.P("~/projects/b/build"), ok);
        Assert.DoesNotContain(ok, p => p.Contains("Documents") || p.Contains("linked") || p == box.Home);
        Assert.All(items.Where(i => i.Path.Contains("Documents")), i => Assert.False(i.Selectable));
        Assert.Equal("Build output: a/build", items.Single(i => i.Path == box.P("~/projects/a/build")).Display);

        var r = box.Delete(items.Single(i => i.Path == box.P("~/projects/a/build")));
        Assert.True(r.Success, r.Message);
        Assert.False(Directory.Exists(box.P("~/projects/a/build")));
        Assert.True(File.Exists(box.P("~/.local/share/Trash/files/build/out.bin")));
        Box.AssertIntact(doc);
    }

    [LinuxFact]
    public void WhatGoesToTheTrashIsNeverDeletedForGood()
    {
        using var box = new Box();
        box.File("~/projects/a/build/out.bin", "x");
        box.Settings.ExtraScanFolders.Add(new ScanFolder { Pattern = "~/projects/*/build" });
        var item = box.Item("extra-folders", "~/projects/a/build");
        item.Mode = DeleteMode.Permanent;   // a page that got it wrong
        var r = box.Delete(item);
        Assert.Equal(DeleteMode.Recycle, r.Mode);
        Assert.True(File.Exists(box.P("~/.local/share/Trash/files/build/out.bin")), r.Message);
    }

    [SudoFact, Trait("Needs", "Sudo")]
    public void ACacheFolderOnADriveOfItsOwnIsStillCleaned()
    {
        using var box = new Box();
        box.Dir("~/.cache");
        box.MountTmpfs("~/.cache");
        box.File("~/.cache/thumbnails/a");
        var r = box.Delete(box.Item("thumbnails", "~/.cache/thumbnails"));
        Assert.True(r.Success, r.Message);
    }

    [LinuxFact]
    public void ExtraFoldersWaitForTheirIdleDays()
    {
        using var box = new Box { DaysLater = 10 };
        box.File("~/projects/a/build/out.bin", "x");
        box.Settings.ExtraScanFolders.Add(new ScanFolder { Pattern = "~/projects/*/build", IdleDays = 20 });
        Assert.Empty(box.Items("extra-folders"));
        box.DaysLater = 30;
        Assert.Single(box.Items("extra-folders"));
    }

    [LinuxFact]
    public void SystemPlacesAreOnlyMeasured()
    {
        using var box = new Box();
        var rpm = box.File("system/var/cache/libdnf5/fedora/packages/a.rpm", new string('r', 50_000));
        box.File("system/var/lib/snapd/snaps/tool_1.snap", new string('s', 9_000));
        box.File("system/var/lib/snapd/snaps/tool_2.snap", new string('s', 9_000));
        box.Link("system/snap/tool/current", "system/snap/tool/2");
        var shared = box.File("system/var/lib/flatpak/repo/objects/ab", new string('r', 30_000));
        box.Dir("system/var/lib/flatpak/runtime/org.x.Platform");
        Assert.Equal(0, TestPlace.Run("ln", shared, box.P("system/var/lib/flatpak/runtime/org.x.Platform/lib.so")));
        Assert.True(Assert.Single(box.Items("flatpak-runtimes")).Bytes >= 30_000);

        var dnf = Assert.Single(box.Items("dnf-cache"));
        Assert.True(dnf.Bytes >= 50_000);
        Assert.False(dnf.Selectable);
        Assert.Contains("password", dnf.Denied);
        Assert.Contains("refused", box.Delete(dnf).Message);
        Assert.True(File.Exists(rpm));
        Assert.Equal(box.P("system/var/lib/snapd/snaps/tool_1.snap"), Assert.Single(box.Items("old-snaps")).Path);
        Assert.Empty(box.Items("apt-cache"));
    }

    // Demo.On is global and other tests run at the same time: the sample data is checked on its own
    [LinuxFact]
    public void DemoDataIsNeutral()
    {
        var items = CleanDemo.Results().SelectMany(r => r.Items).ToList();
        Assert.NotEmpty(items);
        Assert.All(items, i => Assert.StartsWith("/home/user/", i.Path));
    }

    /// <summary>A look at the real home folder of the account that runs the tests. Reads only. Set QS_DRY_RUN to a file to write it.</summary>
    [LinuxFact]
    public void DryRunScanOfTheRealHome()
    {
        if (Environment.GetEnvironmentVariable("QS_DRY_RUN") is not { Length: > 0 } report) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var results = CleanerEngine.ScanAll(new CleanContext(new AppSettings()), null, default);
        var lines = new List<string> { $"scan: {sw.ElapsedMilliseconds} ms, home {LinuxEnv.Current().Home}" };
        foreach (var r in results)
        {
            lines.Add($"{r.Category.Id}: {r.Items.Count} item(s), {r.TotalBytes} bytes{(r.Error != null ? " ERROR " + r.Error : "")}");
            lines.AddRange(r.Items.Take(12).Select(i => $"    {i.Bytes,12}  {i.Path}{(i.Denied != null ? "  [" + i.Denied + "]" : "")}"));
        }
        File.WriteAllLines(report, lines);
    }
}
