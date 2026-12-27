using QuickSweep.Core;
using QuickSweep.Core.Cleaner;
using Xunit;

namespace QuickSweep.Linux.Tests.Clean;

public class GuardTests
{
    [LinuxTheory]
    [InlineData("~")]
    [InlineData("~/..")]
    [InlineData("~/.cache")]                         // the whole cache folder: only named things in it
    [InlineData("~/.cache/thumbnails/../../.ssh")]
    [InlineData("~/.ssh")]
    [InlineData("~/.ssh/id_ed25519")]
    [InlineData("~/.gnupg/private-keys-v1.d")]
    [InlineData("~/.password-store/mail")]
    [InlineData("~/.config")]
    [InlineData("~/.config/app/settings.ini")]
    [InlineData("~/.config/google-chrome/Default/Login Data")]
    [InlineData("~/.local/share")]
    [InlineData("~/.local/share/app/save")]
    [InlineData("~/.local/share/keyrings/login.keyring")]
    [InlineData("~/.mozilla/firefox/abc.default/logins.json")]
    [InlineData("~/.thunderbird/x")]
    [InlineData("~/.bitcoin/wallet.dat")]
    [InlineData("~/Documents")]
    [InlineData("~/Documents/a.txt")]
    [InlineData("~/Desktop/x")]
    [InlineData("~/Pictures/2020")]
    [InlineData("~/Videos")]
    [InlineData("~/Music/x")]
    [InlineData("~/Downloads/big.iso")]
    [InlineData("~/Dropbox/x")]
    [InlineData("~/.var/app/org.x.Y/config")]
    [InlineData("~/.var/app/org.x.Y/cache")]          // only for a category that names it
    [InlineData("~/snap/firefox/common/.mozilla/firefox")]
    [InlineData("~/projects/app/.git")]
    [InlineData("~/projects/app/.git/objects/ab")]
    [InlineData("/")]
    [InlineData("/home")]
    [InlineData("/home/someone-else")]
    [InlineData("/etc/passwd")]
    [InlineData("/usr/lib")]
    [InlineData("/var/lib/thing")]
    [InlineData("/var/tmp")]
    [InlineData("/mnt/disk")]
    [InlineData("/media/user/USB")]
    [InlineData("/run/media/user/USB")]
    [InlineData("/proc/1")]
    [InlineData("relative/path")]
    [InlineData("")]
    public void Denies(string path)
    {
        using var box = new Box();
        var full = path.StartsWith('~') ? box.Home + path[1..] : path;
        Assert.False(box.Guard().Check(full).Allowed, full);
    }

    [LinuxTheory]
    [InlineData("~/.cache/pip")]
    [InlineData("~/.cache/thumbnails/large")]
    [InlineData("~/projects/app/node_modules")]
    [InlineData("~/documents")]                       // names are case sensitive: this is another folder
    [InlineData("~/.npm/_cacache")]
    [InlineData("/data/stuff/build")]
    [InlineData("/mnt/disk/projects/build")]
    public void Allows(string path)
    {
        using var box = new Box();
        var full = path.StartsWith('~') ? box.Home + path[1..] : path;
        var r = box.Guard().Check(full);
        Assert.True(r.Allowed, full + ": " + r.Reason);
    }

    [LinuxFact]
    public void AClosedPlaceOpensOnlyForTheNamedFolder()
    {
        using var box = new Box();
        var guard = box.Guard();
        var cache = box.P("~/.config/discord/Cache");
        var open = new[] { cache };
        Assert.True(guard.Check(cache, open).Allowed);
        Assert.True(guard.Check(cache + "/f_0001", open).Allowed);
        Assert.False(guard.Check(box.P("~/.config/discord"), open).Allowed);
        Assert.False(guard.Check(box.P("~/.config/discord/settings.json"), open).Allowed);
        Assert.False(guard.Check(box.P("~/.config/discord/CacheX"), open).Allowed);
        // an opening does not unlock what is never touched
        var docs = box.P("~/Documents/x");
        Assert.False(guard.Check(docs, new[] { docs }).Allowed);
        var mozilla = box.P("~/.var/app/a.b.C/.mozilla");
        Assert.False(guard.Check(mozilla, new[] { mozilla }).Allowed);
    }

    [LinuxFact]
    public void UserFoldersInAnyLanguageAndPlaceAreProtected()
    {
        using var box = new Box();
        box.File("~/.config/user-dirs.dirs",
            "# comment\nXDG_DOCUMENTS_DIR=\"$HOME/Έγγραφα\"\nXDG_DOWNLOAD_DIR=\"" + box.Outside + "/dl\"\nXDG_DESKTOP_DIR=\"$HOME/\"\n");
        var guard = box.Guard();
        Assert.False(guard.Check(box.P("~/Έγγραφα/a")).Allowed);
        Assert.False(guard.Check(box.P("outside/dl/a.iso")).Allowed);
        Assert.True(guard.Check(box.P("~/projects/x")).Allowed, "\"$HOME/\" switches a folder off; it must not protect the whole home");
    }

    [LinuxFact]
    public void ADocumentsFolderThatIsALinkStaysProtectedUnderItsOtherName()
    {
        using var box = new Box();
        box.Dir("outside/realdocs/old");
        box.Link("~/Documents", "outside/realdocs");
        var guard = box.Guard();
        Assert.False(guard.Check(box.P("outside/realdocs/old")).Allowed);
        box.Settings.ExtraScanFolders.Add(new ScanFolder { Pattern = box.Outside + "/realdocs/*" });
        box.File("outside/realdocs/old/a");
        Assert.All(box.Items("extra-folders"), i => Assert.False(i.Selectable));
    }

    [LinuxFact]
    public void YourProtectedFolders()
    {
        using var box = new Box();
        box.Dir("~/Work/keep");
        box.Settings.ProtectedFolders.AddRange(new[] { "~/Work/keep", box.Root + "/outside/**/src", "relative/ignored", "~/Sh?re*" });
        var g = box.Guard();
        Assert.False(g.Check(box.P("~/Work/keep")).Allowed);
        Assert.False(g.Check(box.P("~/Work/keep/deep/file")).Allowed);
        Assert.False(g.Check(box.P("outside/a/b/src/main.c")).Allowed);
        Assert.False(g.Check(box.P("~/Shared stuff/x")).Allowed);
        Assert.True(g.Check(box.P("~/Work/keepsake")).Allowed);
        Assert.True(g.Check(box.P("outside/src-not")).Allowed);
    }

    [LinuxFact]
    public void PatternsThatProtectNothingSaySo()
    {
        using var box = new Box();
        foreach (var bad in new[] { "", "Work", "relative/path", "/a/../b", "/", @"D:\Important", "~other/x" })
            Assert.NotNull(PathGuard.CheckUserPattern(bad, box.Env, true).Error);
        Assert.NotNull(PathGuard.CheckUserPattern("~/no-such-folder", box.Env, true).Warning);
        box.Dir("~/there");
        var ok = PathGuard.CheckUserPattern("\"$HOME/there\"", box.Env, true);
        Assert.Null(ok.Error);
        Assert.Null(ok.Warning);
        Assert.Equal(box.P("~/there"), ok.Pattern);
    }

    [LinuxFact]
    public void CheckTreeLooksInside()
    {
        using var box = new Box();
        box.File("outside/proj/node_modules/dep/.git/HEAD");
        box.File("outside/junk/x");
        box.File("outside/repo/.git");                               // a worktree has a file called .git
        box.Link("outside/linked", "outside/junk");
        box.File("outside/junk/sub/y");
        var g = box.Guard();
        Assert.Contains("git", g.CheckTree(box.P("outside/proj")).Reason);
        Assert.False(g.CheckTree(box.P("outside/repo")).Allowed);
        Assert.True(g.CheckTree(box.P("outside/junk")).Allowed);
        Assert.False(g.CheckTree(box.P("outside/linked/sub")).Allowed);
    }

    [LinuxFact]
    public void AnXdgBaseThatContainsTheHomeFolderIsNotBelieved()
    {
        using var box = new Box();
        foreach (var bad in new[] { "/", box.Home, box.Root, "relative/cache", "" })
        {
            var env = box.MakeEnv(box.Home, n => n == "XDG_CACHE_HOME" ? bad : null);
            Assert.Equal(box.Home + "/.cache", env.Cache);
        }
        Assert.Equal(box.P("outside/cache"), box.MakeEnv(box.Home, n => n == "XDG_CACHE_HOME" ? box.P("outside/cache") : null).Cache);
        Assert.NotNull(box.MakeEnv("/").Unusable);
    }
}
