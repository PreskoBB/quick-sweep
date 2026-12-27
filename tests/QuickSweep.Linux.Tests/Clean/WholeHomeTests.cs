using QuickSweep.Core;
using QuickSweep.Core.Cleaner;
using QuickSweep.Native;
using Xunit;

namespace QuickSweep.Linux.Tests.Clean;

/// <summary>
/// A whole home folder with every category in it, listed with checksums before and after. Exactly the expected items may be gone:
/// the expectation is written down here, it is not taken from the scan.
/// </summary>
public class WholeHomeTests
{
    /// <summary>What may go. A trailing "/" means the folder is emptied and stays.</summary>
    static readonly string[] Gone =
    {
        "C/thumbnails/", "C/mozilla/firefox/ab12.default-release/cache2/", "C/google-chrome/Default/Cache/", "C/google-chrome/Default/Code Cache/",
        "C/google-chrome/Profile 1/Cache/", "C/chromium/Default/Cache/", "~/.var/app/org.mozilla.firefox/cache/mozilla/firefox/fp.default/cache2/",
        "~/snap/firefox/common/.cache/mozilla/firefox/sn.default/cache2/",
        "C/mesa_shader_cache/", "C/mesa_shader_cache_db/", "C/radv_builtin_shaders64", "C/nvidia/GLCache/", "~/.nv/ComputeCache/",
        "D/Steam/steamapps/shadercache/620", "D/Steam/steamapps/shadercache/730",
        "C/pip/", "C/uv/archive-v0", "C/uv/wheels-v5", "~/.npm/_cacache/", "~/.npm/_npx/", "C/yarn/", "~/.yarn/berry/cache/", "D/pnpm/store/",
        "~/.cargo/registry/cache/", "~/.cargo/registry/src/", "C/go-build/",
        "~/.gradle/caches/modules-2",
        "F/discord/Cache/", "F/discord/Code Cache/", "F/discord/GPUCache/", "F/Slack/Cache/", "F/Code/CachedData/", "F/Code/CachedExtensionVSIXs/",
        "C/spotify/Browser/Cache/", "C/spotify/Browser/Code Cache/",
        "T/old-build", "T/old.txt", "V/older.bin",
        "D/Trash/files/old report.odt", "D/Trash/files/old-folder", "D/Trash/info/old report.odt.trashinfo", "D/Trash/info/old-folder.trashinfo",
        "C/app/app.log", "S/tool/tool.log.2.gz",
    };

    /// <summary>What moves to the trash instead: path, and the name it gets there.</summary>
    static readonly (string path, string name)[] Moved =
    {
        ("~/.m2/repository/org", "org"), ("~/.var/app/org.example.Removed", "org.example.Removed"), ("~/projects/web/dist", "dist"), ("~/projects/tool/dist", "dist.2"),
    };

    static readonly string[] Stay =
    {
        "~/Documents/thesis.odt", "~/Documents/lab/run.log", "~/Desktop/note.txt", "~/Pictures/2024/a.jpg", "~/Videos/a.mkv", "~/Music/a.flac", "~/Downloads/a.iso",
        "~/Έγγραφα/σύμβαση.odt", "~/.ssh/id_ed25519", "~/.gnupg/private-keys-v1.d/k.key", "~/.password-store/mail.gpg", "~/.bashrc", "~/.npmrc", "~/notes.txt",
        "~/projects/web/src/index.ts", "~/projects/web/.git/HEAD", "~/projects/web/.git/objects/ab/cd", "~/projects/keep/dist/release.zip",
        "~/.mozilla/firefox/ab12.default-release/logins.json", "~/.mozilla/firefox/ab12.default-release/storage/default/https+++x/cache/caches.sqlite",
        "C/mozilla/firefox/ab12.default-release/startupCache/startupCache.8.little", "C/mozilla/firefox/ab12.default-release/OfflineCache/index.sqlite",
        "C/google-chrome/Default/Storage/ext/x", "C/huggingface/hub/models--x/blobs/a", "C/rclone/vfs/remote/not-uploaded.docx", "C/pypoetry/virtualenvs/a/bin/python",
        "C/JetBrains/IdeaIC2025.1/LocalHistory/changes.storageData", "C/keepassxc/keepassxc.ini", "C/unknown-app/data.bin", "C/app/000004.log", "C/app/fresh.log",
        "C/spotify/Storage/ab/song.file", "C/uv/.lock", "C/uv/CACHEDIR.TAG", "C/leveldb-app/CURRENT", "C/leveldb-app/old.log", "C/ms-playwright/chromium/chrome",
        "F/google-chrome/Default/Login Data", "F/google-chrome/Default/Bookmarks", "F/discord/Local Storage/leveldb/000005.log", "F/discord/settings.json",
        "F/Slack/storage/root-state.json", "F/Slack/Service Worker/CacheStorage/a", "F/Code/User/settings.json", "F/Code/Backups/1/file", "F/Code/User/workspaceStorage/a/state.vscdb",
        "F/spotify/prefs", "F/autostart/a.desktop",
        "D/Steam/steamapps/compatdata/620/pfx/drive_c/users/steamuser/Saved Games/save.sav", "D/Steam/steamapps/common/Portal/portal.exe", "D/Steam/userdata/1/config.vdf",
        "D/pnpm/global/5/node_modules/x/index.js", "D/keyrings/login.keyring", "D/app/save.db", "D/uv/tools/ruff/bin/ruff", "D/flatpak/repo/config",
        "~/.cargo/bin/tool", "~/.cargo/credentials.toml", "~/.cargo/registry/index/x", "~/go/pkg/mod/a/b.go", "~/.yarn/berry/global/x", "~/.npm/_logs/a-debug-0.log",
        "~/.gradle/gradle.properties", "~/.gradle/caches/8.14/fresh.bin", "~/.m2/settings.xml", "~/.m2/repository/com/fresh.jar",
        "~/.var/app/org.mozilla.firefox/.mozilla/firefox/fp.default/places.sqlite", "~/.var/app/org.example.Installed/data/save", "~/.var/app/org.example.Installed/cache/tmp/x",
        "~/.var/app/org.keepassxc.KeePassXC/data/x", "~/snap/firefox/common/.mozilla/firefox/sn.default/key4.db", "~/snap/firefox/common/Downloads/a.pdf",
        "T/fresh.txt", "T/.X11-unix/X0", "T/systemd-private-1/x", "V/recent.bin", "S/tool/state.json", "S/wireplumber/default-nodes",
        "outside/drive/movie.mkv",
    };

    [LinuxTheory]
    [InlineData("plain")]
    [InlineData("the home folder is reached through a link")]
    [InlineData("the cache folder is a link to another place")]
    [InlineData("every base folder is somewhere else")]
    [InlineData("settings and home are git repositories")]
    public void ExactlyTheExpectedItemsAreGone(string layout)
    {
        using var box = new Box { DaysLater = 100 };
        string cache = "~/.cache", config = "~/.config", data = "~/.local/share", state = "~/.local/state";
        if (layout.StartsWith("every")) (cache, config, data, state) = ("outside/xdg/cache", "outside/xdg/config", "outside/xdg/data", "outside/xdg/state");
        if (layout.StartsWith("the cache")) { box.Dir("outside/ssd/cache"); box.Link("~/.cache", "outside/ssd/cache"); cache = "outside/ssd/cache"; }
        string At(string p) => box.P(p switch
        {
            _ when p.StartsWith("C/") => cache + p[1..], _ when p.StartsWith("F/") => config + p[1..], _ when p.StartsWith("D/") => data + p[1..],
            _ when p.StartsWith("S/") => state + p[1..], _ when p.StartsWith("T/") => "tmp" + p[1..], _ when p.StartsWith("V/") => "vartmp" + p[1..], _ => p,
        });

        foreach (var s in Stay) box.File(At(s), "keep " + s);
        foreach (var g in Gone)
        {
            if (g.EndsWith('/')) { box.File(At(g) + "a/b/one", "cached " + g); box.File(At(g) + "two", "cached too " + g); box.Link(At(g) + "a/way-out", "~/Documents"); }
            else if (g.EndsWith(".log") || g.EndsWith(".gz") || g.EndsWith(".txt") || g.EndsWith(".bin") || g.EndsWith("64") || g.EndsWith(".odt") || g.EndsWith("info")) box.File(At(g), "cached " + g);
            else box.File(At(g) + "/sub/one", "cached " + g);
        }
        foreach (var (path, _) in Moved) box.File(path + "/sub/file", "moved " + path);
        box.File(At("F/user-dirs.dirs"), "XDG_DOCUMENTS_DIR=\"$HOME/Έγγραφα\"\n");
        box.Dir("system/var/lib/flatpak/app/org.example.Installed");
        box.Dir("system/var/lib/flatpak/app/org.mozilla.firefox");
        // a project whose node_modules shares files with the pnpm store
        box.Dir("~/projects/web/node_modules/dep");
        Assert.Equal(0, TestPlace.Run("ln", At("D/pnpm/store/") + "two", box.P("~/projects/web/node_modules/dep/index.js")));
        foreach (var fresh in new[] { "C/app/fresh.log", "T/fresh.txt", "V/recent.bin", "~/.gradle/caches/8.14/fresh.bin", "~/.m2/repository/com/fresh.jar" }) Box.Touch(At(fresh), 95);
        if (layout.StartsWith("settings")) { box.File("~/.git/HEAD", "ref"); box.File(At("F/.git/HEAD"), "ref"); }
        box.Settings.ExtraScanFolders.Add(new ScanFolder { Pattern = "~/projects/*/dist" });
        box.Settings.ProtectedFolders.Add("~/projects/keep");

        string homeVariable = box.Home;
        if (layout.StartsWith("the home")) homeVariable = box.Link("linked-home", "home");
        var env = box.MakeEnv(homeVariable, n => !layout.StartsWith("every") ? null : n switch
        {
            "XDG_CACHE_HOME" => box.P(cache), "XDG_CONFIG_HOME" => box.P(config) + "/", "XDG_DATA_HOME" => box.P(data), "XDG_STATE_HOME" => box.P(state), _ => null,
        });
        var before = Listing.Of(box.Root);

        var ctx = new CleanContext(box.Settings, env);
        var results = CleanerEngine.ScanAll(ctx, null, default);
        Assert.All(results, r => Assert.Null(r.Error));
        // the trash first: what the run itself moves there must stay
        var items = results.Where(r => !r.Category.ManagedByWindows).OrderBy(r => r.Category.Id != "trash").SelectMany(r => r.Items).Where(i => i.Selectable).ToList();
        var done = new Deleter(ctx) { DryRun = false }.Run(items, false, null, default);
        Assert.All(done, r => Assert.True(r.Success, r.Path + ": " + r.Message));
        var after = Listing.Of(box.Root);

        // ---- by hand, from the lists above -------------------------------------------------------------------------------------
        var trash = At("D/Trash/");
        bool Expected(string path) => Gone.Any(g => g.EndsWith('/') ? path.StartsWith(At(g), StringComparison.Ordinal) : LinuxEnv.IsUnder(path, At(g)))
            || Moved.Any(m => LinuxEnv.IsUnder(path, box.P(m.path)));
        var files = before.Files.Where(f => !Expected(f.Key)).ToDictionary(f => f.Key, f => f.Value);
        foreach (var (path, name) in Moved)
            foreach (var f in before.Files.Where(f => LinuxEnv.IsUnder(f.Key, box.P(path)))) files[$"{trash}files/{name}{f.Key[box.P(path).Length..]}"] = f.Value;

        var records = after.Files.Keys.Where(k => k.StartsWith(trash + "info/")).Select(k => k[(trash.Length + 5)..]).Order().ToList();
        Assert.Equal(Moved.Select(m => m.name + ".trashinfo").Order(), records);
        var left = after.Files.Where(f => !f.Key.StartsWith(trash + "info/")).ToDictionary(f => f.Key, f => f.Value);
        // two folders of one name: which of them came first does not matter
        string[] Text(Dictionary<string, string> d) => d.Select(f => f.Key.Replace(box.Root, "").Replace("/dist.2/", "/dist/") + " = " + f.Value).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(Text(files), Text(left));

        // no folder outside the items disappeared, and no permission changed
        foreach (var (folder, mode) in before.Folders)
            if (!Expected(folder)) Assert.Equal(mode, Assert.Contains(folder, (IDictionary<string, string>)after.Folders));
    }
}
