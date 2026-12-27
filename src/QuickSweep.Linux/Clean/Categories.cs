using System.Text.RegularExpressions;
using QuickSweep.Native;

namespace QuickSweep.Core.Cleaner;

/// <summary>One folder or file a category looks at.</summary>
/// <param name="Children">every entry inside is its own item (the folder stays); false: the path itself is the item</param>
/// <param name="CloseFirst">the program that must not be running</param>
internal sealed record Spot(string Path, string Display, bool Children, string? CloseFirst = null, DeleteMode? Mode = null);

internal sealed class LinuxCategory
{
    public required CleanCategory Info;
    public required Func<CleanContext, IEnumerable<Spot>> Spots;
    /// <summary>Why this item does not qualify (yet), or null. Such items are not listed, and it is asked again before deleting.</summary>
    public Func<CleanContext, Spot, string, Inspection, string?>? NotYet;
    /// <summary>Why this item must not go although it is in a cache folder, or null. Such items are listed with the reason.</summary>
    public Func<CleanContext, string, string?>? Refuse;
    /// <summary>Left alone while a program has something in it open or runs from it, whatever the program is called.</summary>
    public bool OnlyUnused;
    /// <summary>The path that opens a closed place (settings and data folders) for an item.</summary>
    public Func<Spot, string, string> Opening = (spot, _) => spot.Path;
    /// <summary>The item folder itself is removed. False: a cache folder is emptied and stays.</summary>
    public bool RemovesFolder;
}

/// <summary>The catalogue of things the cleaner knows how to find on Linux, and why each one is safe.</summary>
public static class Categories
{
    public const int LogDays = 14, GradleDays = 30, MavenDays = 90, LeftoverDays = 30;

    public static List<CleanCategory> All() => Linux().Select(c => c.Info).ToList();

    static LinuxCategory Make(string id, string group, string title, string what, string whySafe, string regen,
        Func<CleanContext, IEnumerable<Spot>> spots, DeleteMode mode = DeleteMode.Permanent, bool askFirst = false, string command = "")
    {
        bool managed = command.Length > 0;
        var info = new CleanCategory
        {
            Id = id, Group = group, Title = title, What = what, WhySafe = whySafe, Regen = regen, Mode = mode,
            AskFirst = askFirst, Command = command, ManagedByWindows = managed, NeedsAdmin = managed,
            Roots = c => spots(c).Select(s => new RootSpec(s.Path, s.Display, s.Children)).ToList(),
        };
        return new LinuxCategory { Info = info, Spots = spots };
    }

    internal static List<LinuxCategory> Linux()
    {
        var tmp = Make("tmp-files", "System", "Old temporary files",
            "Scratch files of yours that nothing has used for a while: 7 days in /tmp, 30 days in /var/tmp.",
            "Only files you own that no program has open. Sockets, pipes and the folders of the system and the desktop are left alone.",
            "Nothing to rebuild; programs recreate what they need.", TmpSpots);
        tmp.NotYet = TmpNotYet;

        var logs = Make("old-logs", "System", "Old log files of apps",
            $"Log files below your cache and state folders that have not been written to for {LogDays} days.",
            "Only files named like logs that no program has open. Databases that use such names are recognised and left alone.",
            "Apps start new logs.", LogSpots);
        logs.NotYet = (c, _, path, look) =>
            Age(c, look.Newest) < LogDays ? "written recently" : c.InUse(path) ? "in use" : null;

        var java = Make("java-caches", "Developer", "Gradle and Maven downloads (unused for a while)",
            $"Libraries that Gradle and Maven downloaded and have not touched for a while (Gradle {GradleDays} days, Maven {MavenDays}).",
            "Both download again when a build needs it. The Maven folder also holds things you built with \"mvn install\", so it goes to the trash, not away for good.",
            "The next build downloads again.", JavaSpots);
        java.NotYet = (c, spot, path, look) => IsMarker(path) ? "part of the cache folder itself" : Age(c, look.Touched) < (spot.Mode == DeleteMode.Recycle ? MavenDays : GradleDays) ? "used recently" : null;

        var leftovers = Make("flatpak-leftovers", "Apps", "Data of removed Flatpak apps",
            "Folders that Flatpak apps left behind when you removed them (their settings and saved data).",
            "They go to the trash, so you can take them back. Browsers, mail, password managers, wallets and games are never listed, and \"Select all safe\" does not tick these.",
            "Installing the app again starts with default settings.", LeftoverSpots, DeleteMode.Recycle, askFirst: true);
        leftovers.NotYet = LeftoverNotYet;
        leftovers.Opening = (_, item) => item;

        var extra = Make("extra-folders", "Your folders", "Extra folders you listed in Settings",
            "Folders that match the patterns under \"Extra folders to scan\" in Settings (for example build output or caches of your own projects). Empty until you add a pattern.",
            "Only folders you listed are offered. Protected folders are still refused, anything changed in the last 7 days is not ticked automatically, and everything goes to the trash so you can take it back.",
            "Depends on what you listed: rebuilding or downloading again recreates most of it.", ExtraSpots, DeleteMode.Recycle);
        extra.RemovesFolder = true;
        // the settings and data of programs stay closed for these patterns
        extra.Opening = (_, _) => "";

        var browsers = Make("browser-cache", "Browsers", "Browser caches",
            "Downloaded page pieces (images, scripts) that browsers keep so sites load faster. Only cache folders: no passwords, history, bookmarks or logins.",
            "Browsers rebuild their cache automatically. A browser that is running is left alone: close it, then scan again.",
            "Pages load a little slower the first time you revisit them.", BrowserSpots);
        browsers.OnlyUnused = true;

        var dev = Make("dev-caches", "Developer", "Package-manager caches (pip, uv, npm, Yarn, pnpm, Cargo, Go)",
            "Copies of libraries that package managers downloaded earlier so installs are fast and work offline. Projects share the pnpm store by hard links, so only what no project uses is freed.",
            "They are pure caches: the next install downloads what it needs again. Programs, settings and logins are not in them.",
            "The next install or build downloads again (needs the internet; large ones can take minutes). A project that uses Yarn Plug'n'Play does not start until you run \"yarn install\" in it.", DevSpots);
        dev.OnlyUnused = true;
        dev.Refuse = DevRefuse;
        dev.NotYet = (_, _, path, _) => IsMarker(path) ? "part of the cache folder itself" : null;

        var apps = Make("app-caches", "Apps", "App caches (Discord, Slack, VS Code, Spotify)",
            "Pictures, pages and compiled code these apps keep for speed. Not your settings, messages or logins.",
            "Only the named cache folders, and only while the app is closed.",
            "The app downloads them again. Songs you saved in Spotify for offline stay.", AppSpots);
        apps.OnlyUnused = true;

        const string password = "Quick Sweep never asks for your password and never runs this itself. Copy the command and run it in a terminal.";
        return new()
        {
            Make("thumbnails", "Desktop", "Thumbnails",
                "Small preview pictures your file manager made for images, videos and documents.",
                "They are made again from your own files when you open a folder.",
                "Folders with many pictures are slower to show the first time.",
                c => Existing(new Spot(c.Env.Cache + "/thumbnails", "Thumbnails", false), new Spot(c.Env.Home + "/.thumbnails", "Thumbnails (old place)", false))),
            browsers,
            Make("shader-caches", "Graphics", "Graphics shader caches",
                "Compiled shaders that the graphics drivers (Mesa, NVIDIA) and Steam keep so games do not stutter while building them.",
                "The driver builds them again when needed. Nothing of yours is inside.",
                "Games stutter at first while the shaders are built again, then they are smooth again. Videos inside some Steam games can be missing until Steam has downloaded its part again.", ShaderSpots),
            dev,
            java,
            apps,
            tmp,
            Make("trash", "Your files", "Trash",
                "Files you moved to the trash in your file manager.",
                "You already threw them away. Still, emptying is final, so \"Select all safe\" does not tick these.",
                "Nothing comes back.", c => Existing(new Spot(c.Env.Data + "/Trash/files", "Trash", true)), askFirst: true),
            logs,
            leftovers,
            extra,
            Make("dnf-cache", "Needs your password", "Package cache of dnf",
                "Packages and lists that dnf downloaded to install and update the system.", password, "The next update downloads again.",
                c => SystemPart(c, "dnf package cache", "/var/cache/libdnf5", "/var/cache/dnf"), command: "sudo dnf clean all"),
            Make("apt-cache", "Needs your password", "Package cache of apt",
                "Packages that apt downloaded to install and update the system.", password, "A reinstall downloads again.",
                c => SystemPart(c, "apt package cache", "/var/cache/apt/archives"), command: "sudo apt-get clean"),
            Make("pacman-cache", "Needs your password", "Package cache of pacman",
                "Packages that pacman downloaded. The command keeps the ones that are installed now.", password, "Going back to an old version needs a download.",
                c => SystemPart(c, "pacman package cache", "/var/cache/pacman/pkg"), command: "sudo pacman -Sc"),
            Make("zypper-cache", "Needs your password", "Package cache of zypper",
                "Packages that zypper downloaded.", password, "The next update downloads again.",
                c => SystemPart(c, "zypper package cache", "/var/cache/zypp/packages"), command: "sudo zypper clean --all"),
            Make("journal", "Needs your password", "System journal",
                "The log of the whole system. The command keeps the newest 200 MB.", password, "Older entries are gone.",
                c => SystemPart(c, "system journal", "/var/log/journal"), command: "sudo journalctl --vacuum-size=200M"),
            Make("coredumps", "Needs your password", "Crash dumps",
                "Memory images that the system saves when a program crashes. Only useful to debug that exact crash.", password, "A future crash writes a new one.",
                c => SystemPart(c, "crash dumps", "/var/lib/systemd/coredump"), command: "sudo find /var/lib/systemd/coredump -type f -delete"),
            Make("flatpak-runtimes", "Needs your password", "Flatpak runtimes nothing uses",
                "Shared parts of Flatpak apps. The size shown is all runtimes; the command removes only those no installed app needs.", "Flatpak decides what is unused and asks before it removes anything.", "An app that needs one downloads it again.",
                c => SystemPart(c, "all Flatpak runtimes", "/var/lib/flatpak/runtime"), command: "flatpak uninstall --unused"),
            Make("old-snaps", "Needs your password", "Old versions of snaps",
                "snapd keeps earlier versions of each snap so it can go back to them.", password, "Going back to that version needs a download.", OldSnaps,
                command: "snap list --all | awk '/disabled/{print $1, $3}' | while read n r; do sudo snap remove \"$n\" --revision=\"$r\"; done"),
        };
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------

    internal static double Age(CleanContext c, DateTime when) => (c.Env.Now() - when).TotalDays;

    static bool Exists(string path) => LinuxFs.LStat(path, out _) == 0;
    static bool IsFolder(string path) => LinuxFs.LStat(path, out var st) == 0 && st.IsDir;

    static List<Spot> Existing(params Spot[] spots) => spots.Where(s => Exists(s.Path)).ToList();
    static List<Spot> Existing(IEnumerable<Spot> spots) => spots.Where(s => Exists(s.Path)).ToList();

    static IEnumerable<string> Folders(string dir) => LinuxFs.ListNames(dir).Where(n => IsFolder(LinuxEnv.Join(dir, n)));

    /// <summary>The cache folder of each Flatpak app, and of each snap.</summary>
    static IEnumerable<string> FlatpakCaches(CleanContext c) => Folders(c.Env.Home + "/.var/app").Select(id => $"{c.Env.Home}/.var/app/{id}/cache");

    static readonly Dictionary<string, string[]> ProgramNames = new()
    {
        ["Firefox"] = new[] { "firefox", "firefox-bin", "firefox-esr", "firefox.real" },
        ["Chrome"] = new[] { "chrome", "google-chrome", "google-chrome-stable" },
        // Chromium from Flatpak or a snap calls itself "chrome" too
        ["Chromium"] = new[] { "chromium", "chromium-browser", "chromium-browse", "chrome" },
        ["Brave"] = new[] { "brave", "brave-browser", "brave-browser-stable" },
        ["Edge"] = new[] { "msedge", "microsoft-edge", "microsoft-edge-stable" },
        ["Vivaldi"] = new[] { "vivaldi", "vivaldi-bin", "vivaldi-stable" },
        ["Opera"] = new[] { "opera" },
        ["Discord"] = new[] { "discord", "discordptb", "discordcanary" },
        ["Slack"] = new[] { "slack" },
        ["Visual Studio Code"] = new[] { "code" },
        ["Spotify"] = new[] { "spotify" },
        ["Steam"] = new[] { "steam", "steamwebhelper" },
        ["a Gradle daemon"] = Array.Empty<string>(),
        ["Maven"] = Array.Empty<string>(),
    };

    internal static bool Running(CleanContext c, string program)
    {
        var names = ProgramNames[program];
        return c.Programs().Any(p => p.Uid == c.Env.Uid && (program switch
        {
            "a Gradle daemon" => p.CommandLine.Contains("org.gradle.launcher.daemon", StringComparison.Ordinal) || p.CommandLine.Contains("GradleDaemon", StringComparison.Ordinal),
            "Maven" => p.CommandLine.Contains("org.codehaus.plexus.classworlds", StringComparison.Ordinal),
            _ => p.Names.Any(n => names.Contains(n, StringComparer.OrdinalIgnoreCase)),
        }));
    }

    // ---- browsers and apps ------------------------------------------------------------------------------------------------

    static IEnumerable<Spot> BrowserSpots(CleanContext c)
    {
        string home = c.Env.Home;
        var spots = new List<Spot>();

        // Firefox: one cache2 per profile
        foreach (var (where, root) in new[]
        {
            ("", c.Env.Cache + "/mozilla/firefox"),
            (" (Flatpak)", home + "/.var/app/org.mozilla.firefox/cache/mozilla/firefox"),
            (" (Snap)", home + "/snap/firefox/common/.cache/mozilla/firefox"),
        })
            foreach (var profile in Folders(root))
                spots.Add(new Spot($"{root}/{profile}/cache2", $"Firefox{where} ({profile})", false, "Firefox"));

        foreach (var (name, folder, flatpak, snap) in new[]
        {
            ("Chrome", "google-chrome", "com.google.Chrome", ""),
            ("Chromium", "chromium", "org.chromium.Chromium", "chromium"),
            ("Brave", "BraveSoftware/Brave-Browser", "com.brave.Browser", "brave"),
            ("Edge", "microsoft-edge", "com.microsoft.Edge", ""),
            ("Vivaldi", "vivaldi", "com.vivaldi.Vivaldi", "vivaldi"),
            ("Opera", "opera", "com.opera.Opera", "opera"),
        })
        {
            var roots = new List<(string, string)> { ("", $"{c.Env.Cache}/{folder}"), (" (Flatpak)", $"{home}/.var/app/{flatpak}/cache/{folder}") };
            if (snap.Length > 0) roots.Add((" (Snap)", $"{home}/snap/{snap}/common/.cache/{folder}"));
            foreach (var (where, root) in roots)
            {
                var profiles = Folders(root).Where(p => p == "Default" || p.StartsWith("Profile ", StringComparison.Ordinal)).Select(p => (p + ": ", $"{root}/{p}"));
                // Opera also keeps a cache directly in its folder
                if (name == "Opera") profiles = profiles.Append(("", root));
                foreach (var (profile, dir) in profiles)
                    foreach (var sub in new[] { "Cache", "Code Cache", "GPUCache" })
                        spots.Add(new Spot($"{dir}/{sub}", $"{name}{where} {profile}{sub}", false, name));
            }
        }
        return Existing(spots);
    }

    static IEnumerable<Spot> AppSpots(CleanContext c)
    {
        string home = c.Env.Home, flat = home + "/.var/app";
        var spots = new List<Spot>();
        void Add(string name, string program, string root, params string[] subs)
        {
            foreach (var sub in subs) spots.Add(new Spot($"{root}/{sub}", $"{name}: {sub}", false, program));
        }
        var chromium = new[] { "Cache", "Code Cache", "GPUCache" };
        Add("Discord", "Discord", c.Env.Config + "/discord", chromium);
        Add("Discord PTB", "Discord", c.Env.Config + "/discordptb", chromium);
        Add("Discord Canary", "Discord", c.Env.Config + "/discordcanary", chromium);
        Add("Discord (Flatpak)", "Discord", flat + "/com.discordapp.Discord/config/discord", chromium);
        // never "Service Worker": pages keep what they need offline there, and nothing says it can be fetched again
        Add("Slack", "Slack", c.Env.Config + "/Slack", chromium);
        Add("Slack (Flatpak)", "Slack", flat + "/com.slack.Slack/config/Slack", chromium);
        var code = chromium.Concat(new[] { "CachedData", "CachedExtensionVSIXs" }).ToArray();
        Add("VS Code", "Visual Studio Code", c.Env.Config + "/Code", code);
        Add("VS Code (Flatpak)", "Visual Studio Code", flat + "/com.visualstudio.code/config/Code", code);
        // never "Storage" (or "Data", as old versions called it): the songs saved for offline are in there
        Add("Spotify", "Spotify", c.Env.Cache + "/spotify", "Browser/Cache", "Browser/Code Cache", "Browser/GPUCache");
        Add("Spotify (Flatpak)", "Spotify", flat + "/com.spotify.Client/cache/spotify", "Browser/Cache", "Browser/Code Cache", "Browser/GPUCache");
        return Existing(spots);
    }

    static IEnumerable<Spot> ShaderSpots(CleanContext c)
    {
        string home = c.Env.Home;
        var spots = new List<Spot>();
        foreach (var (cache, label) in new[] { (c.Env.Cache, "") }.Concat(FlatpakCaches(c).Select(f => (f, $" ({LinuxEnv.NameOf(LinuxEnv.ParentOf(f))})"))))
            foreach (var (sub, name) in new[]
            {
                ("mesa_shader_cache", "Mesa"), ("mesa_shader_cache_db", "Mesa"), ("mesa_shader_cache_sf", "Mesa"),
                ("radv_builtin_shaders32", "AMD (radv)"), ("radv_builtin_shaders64", "AMD (radv)"), ("nvidia/GLCache", "NVIDIA"),
            })
                spots.Add(new Spot($"{cache}/{sub}", $"{name} shader cache{label}: {sub}", false));
        spots.Add(new Spot(home + "/.nv/GLCache", "NVIDIA shader cache (.nv/GLCache)", false));
        spots.Add(new Spot(home + "/.nv/ComputeCache", "NVIDIA compute cache (.nv/ComputeCache)", false));
        foreach (var (steam, label) in new[]
        {
            (c.Env.Data + "/Steam", ""), (home + "/.steam/steam", ""), (home + "/.steam/debian-installation", ""),
            (home + "/.var/app/com.valvesoftware.Steam/.local/share/Steam", " (Flatpak)"), (home + "/snap/steam/common/.local/share/Steam", " (Snap)"),
        })
        {
            // ~/.steam/steam is usually a link to the first one
            if (IsFolder(steam)) spots.Add(new Spot(steam + "/steamapps/shadercache", "Steam shader cache" + label, true, "Steam"));
        }
        return Existing(spots);
    }

    // ---- developer caches ---------------------------------------------------------------------------------------------------

    static IEnumerable<Spot> DevSpots(CleanContext c)
    {
        string home = c.Env.Home, cache = c.Env.Cache;
        return Existing(
            new Spot(cache + "/pip", "pip cache", false),
            // uv keeps git checkouts in here: item by item, so one of them does not protect the whole cache
            new Spot(cache + "/uv", "uv cache", true),
            new Spot(home + "/.npm/_cacache", "npm cache", false),
            new Spot(home + "/.npm/_npx", "npx downloads", false),
            new Spot(cache + "/yarn", "Yarn cache", false),
            new Spot(home + "/.yarn/berry/cache", "Yarn (berry) cache", false),
            new Spot(c.Env.Data + "/pnpm/store", "pnpm store", false),
            new Spot(home + "/.pnpm-store", "pnpm store (old place)", false),
            new Spot(home + "/.cargo/registry/cache", "Cargo downloaded crates", false),
            new Spot(home + "/.cargo/registry/src", "Cargo unpacked crates", false),
            new Spot(cache + "/go-build", "Go build cache", false));
    }

    /// <summary>uv locks its cache with one, and backup programs leave the folder out because of the other.</summary>
    static bool IsMarker(string path) => LinuxEnv.NameOf(path) is ".lock" or ".gitignore" or "CACHEDIR.TAG";

    /// <summary>Things that live in these cache folders and are not a cache.</summary>
    static string? DevRefuse(CleanContext c, string path)
    {
        // hours of fuzzing find these inputs; "go clean -cache" keeps them too
        if (path == c.Env.Cache + "/go-build" && LinuxFs.ListNames(path + "/fuzz").Count > 0) return "holds fuzzing results that are not rebuilt: run \"go clean -cache\" instead";
        // pnpm's global virtual store: node_modules of projects and of global tools are links into it
        if (LinuxEnv.NameOf(path) is "store" or ".pnpm-store" && Folders(path).Any(v => IsFolder($"{path}/{v}/links")))
            return "installed packages link into it: run \"pnpm store prune\" instead";
        if (LinuxEnv.IsUnder(path, c.Env.Cache + "/uv") && UvLinks(c)) return "uv is set to link packages into it: they would stop working";
        return null;
    }

    static bool UvLinks(CleanContext c)
    {
        if (c.Env.UvLinks) return true;
        var read = SafeIo.TryReadSmall(c.Env.Config + "/uv/uv.toml", 256 * 1024, out var text, out _);
        // a file that is there and cannot be read may say so
        return read == ReadResult.Rejected || Regex.IsMatch(text, "^\\s*link-mode\\s*=\\s*[\"']symlink", RegexOptions.Multiline);
    }

    static IEnumerable<Spot> JavaSpots(CleanContext c) => Existing(
        new Spot(c.Env.Home + "/.gradle/caches", "Gradle caches", true, "a Gradle daemon"),
        new Spot(c.Env.Home + "/.m2/repository", "Maven repository", true, "Maven", DeleteMode.Recycle));

    // ---- temporary files ----------------------------------------------------------------------------------------------------

    static IEnumerable<Spot> TmpSpots(CleanContext c) =>
        // where the home folder is the temporary folder (HOME=/tmp), what is in it is not temporary
        c.Env.TmpRoots.Where(t => IsFolder(t.Path) && !LinuxEnv.IsUnder(t.Path, c.Env.Home)).Select(t => new Spot(t.Path, t.Path, true)).ToList();

    static readonly string[] TmpKeep =
    {
        "systemd-private-", "snap-private-tmp", "snap.", ".dotnet", "dotnet-diagnostic-", "clr-debug-pipe-", "CoreFxPipe_", ".mount_",
        "tmux-", "ssh-", "gpg-", "pulse-", "pipewire-", ".flatpak", "flatpak-", "kde-", "ksocket-", "wayland-", "xauth", "dbus-",
        "at-spi", "gvfs", "fuse", "hsperfdata_", ".java_pid", "sddm", "gdm", "lightdm", "lost+found", "hypr", "sway-", ".X", ".ICE-unix",
        ".XIM-unix", ".font-unix", ".Test-unix", ".esd-", "orbit-", ".Trash", "quicksweep",
    };

    static string? TmpNotYet(CleanContext c, Spot spot, string path, Inspection look)
    {
        var name = LinuxEnv.NameOf(path);
        if (TmpKeep.Any(k => name.StartsWith(k, StringComparison.Ordinal))) return "belongs to the system or the desktop";
        if (LinuxFs.LStat(path, out var st) != 0) return "gone";
        if (st.Uid != c.Env.Uid) return "belongs to another user";
        if (st.IsSpecial || look.Special > 0) return "is or holds a socket or pipe: a program may be using it";
        int days = c.Env.TmpRoots.First(t => t.Path == spot.Path).Days;
        if (Age(c, look.Touched) < days) return $"used in the last {days} days";
        if (c.InUse(path)) return "in use by a program";
        return null;
    }

    // ---- logs ---------------------------------------------------------------------------------------------------------------

    static readonly Regex LogName = new(@"\.(log|log\.\d{1,3}|log\.old|log\.gz|log\.\d{1,3}\.gz|log\.xz|log\.zst)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>LevelDB and RocksDB (Chromium, Electron) name their journals 000003.log: deleting one loses data.</summary>
    internal static bool LooksLikeLog(string name) => LogName.IsMatch(name) && !name[..name.IndexOf('.')].All(char.IsAsciiDigit);

    static IEnumerable<Spot> LogSpots(CleanContext c)
    {
        var found = new List<Spot>();
        var mounts = c.Env.MountPoints();
        foreach (var root in new[] { c.Env.Cache, c.Env.State }.Distinct())
        {
            if (LinuxFs.LStat(root, out var top) != 0 || !top.IsDir) continue;
            var stack = new Stack<(string dir, int depth)>();
            stack.Push((root, 0));
            while (stack.Count > 0 && found.Count < 2000)
            {
                var (dir, depth) = stack.Pop();
                var names = LinuxFs.ListNames(dir);
                // folders of git, LevelDB and RocksDB, Mnesia
                if (names.Any(n => n is ".git" or "CURRENT" or "schema.DAT" or "LATEST.LOG" || n.StartsWith("MANIFEST-", StringComparison.Ordinal) || n.EndsWith(".ldb", StringComparison.Ordinal) || n.EndsWith(".sst", StringComparison.Ordinal))) continue;
                foreach (var name in names)
                {
                    var path = LinuxEnv.Join(dir, name);
                    if (LinuxFs.LStat(path, out var st) != 0 || st.Uid != c.Env.Uid || st.Dev != top.Dev || mounts.Contains(path)) continue;
                    if (st.IsDir) { if (depth < 6 && name != "quicksweep") stack.Push((path, depth + 1)); }
                    // HSQLDB keeps the last changes of X.script in X.log
                    else if (st.IsFile && LooksLikeLog(name) && !names.Contains(name[..name.LastIndexOf('.')] + ".script") && (c.Env.Now() - st.Written).TotalDays >= LogDays)
                        found.Add(new Spot(path, "Log: " + (LinuxEnv.IsUnder(path, c.Env.Home) ? "~" + path[c.Env.Home.Length..] : path), false));
                }
            }
        }
        return found;
    }

    // ---- Flatpak leftovers ------------------------------------------------------------------------------------------------

    static IEnumerable<Spot> LeftoverSpots(CleanContext c)
    {
        var apps = c.Env.Home + "/.var/app";
        // when it cannot be told what is installed, nothing is offered
        return IsFolder(apps) && InstalledFlatpaks(c) != null ? new[] { new Spot(apps, "Flatpak data", true) } : Array.Empty<Spot>();
    }

    /// <summary>The ids of every installed Flatpak app, or null when a configured installation cannot be read.</summary>
    internal static HashSet<string>? InstalledFlatpaks(CleanContext c)
    {
        var places = new List<(string dir, bool required)> { (c.Env.SystemRoot + "/var/lib/flatpak", false), (c.Env.Data + "/flatpak", false) };
        places.AddRange(c.Env.FlatpakDirs.Select(d => (d, true)));
        var conf = c.Env.SystemRoot + "/etc/flatpak/installations.d";
        foreach (var file in LinuxFs.ListNames(conf).Where(f => f.EndsWith(".conf", StringComparison.Ordinal)))
        {
            if (SafeIo.TryReadSmall(conf + "/" + file, 64 * 1024, out var text, out _) != ReadResult.Ok) return null;
            foreach (Match m in Regex.Matches(text, @"^\s*Path\s*=\s*(.+?)\s*$", RegexOptions.Multiline))
                places.Add((c.Env.SystemRoot + m.Groups[1].Value.TrimEnd('/'), true));
        }
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool any = false;
        foreach (var (dir, required, kind) in places.SelectMany(p => new[] { (p.dir, p.required, "app"), (p.dir, false, "runtime") }))
        {
            if (LinuxFs.Stat($"{dir}/{kind}", out var st) == 0 && st.IsDir)
            {
                any |= kind == "app";
                int fd = LinuxFs.Open($"{dir}/{kind}", LinuxFs.O_RDONLY | LinuxFs.O_DIRECTORY);
                if (fd < 0) return null;
                var names = LinuxFs.ReadDir(fd, out _);
                LinuxFs.Close(fd);
                if (names == null) return null;
                foreach (var n in names) ids.Add(FsName.FromBytes(n));
            }
            // an installation on a drive that is not there right now: named by a setting, a link that leads nowhere, or an empty mount point
            else if (required || kind == "app" && Exists(dir) && LinuxFs.ListNames(dir).Count == 0) return null;
        }
        return any ? ids : null;
    }

    // apps whose data people cannot get back: never listed even after removal
    static readonly string[] Precious =
    {
        "firefox", "chrome", "chromium", "brave", "edge", "vivaldi", "opera", "librewolf", "floorp", "zen", "epiphany", "browser",
        "thunderbird", "mail", "geary", "evolution", "keepass", "bitwarden", "password", "secret", "wallet", "exodus", "electrum",
        "monero", "bitcoin", "ledger", "signal", "telegram", "element", "whatsapp", "authenticator", "otp", "nextcloud", "dropbox",
        "sync", "joplin", "obsidian", "logseq", "zettlr", "notes", "steam", "heroic", "lutris", "bottles", "minecraft",
        "prismlauncher", "retroarch", "emulator", "dolphin", "pcsx", "rpcs3", "yuzu", "ryujinx",
    };

    static string? LeftoverNotYet(CleanContext c, Spot spot, string path, Inspection look)
    {
        var id = LinuxEnv.NameOf(path);
        if (LinuxFs.LStat(path, out var st) != 0 || !st.IsDir) return "not an app folder";
        // app ids have at least three parts (org.example.App)
        if (id.Count(ch => ch == '.') < 2) return "not an app id";
        var installed = InstalledFlatpaks(c);
        if (installed == null) return "cannot tell what is installed";
        if (installed.Contains(id)) return "installed";
        if (Precious.Any(p => id.Contains(p, StringComparison.OrdinalIgnoreCase))) return "holds data that cannot be rebuilt";
        if (Age(c, look.Newest) < LeftoverDays) return "used recently";
        if (HasSecrets(path, 0)) return "holds passwords, keys or a wallet";
        return null;
    }

    static bool HasSecrets(string dir, int depth)
    {
        foreach (var name in LinuxFs.ListNames(dir))
        {
            if (name is ".mozilla" or "logins.json" or "key4.db" or "Login Data" or ".ssh" or ".gnupg" or "keyrings"
                || name.Contains("wallet", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".kdbx", StringComparison.OrdinalIgnoreCase)) return true;
            var sub = LinuxEnv.Join(dir, name);
            if (depth < 5 && IsFolder(sub) && HasSecrets(sub, depth + 1)) return true;
        }
        return false;
    }

    // ---- your own folders ---------------------------------------------------------------------------------------------------

    static IEnumerable<Spot> ExtraSpots(CleanContext c)
    {
        var spots = new List<Spot>();
        foreach (var f in c.Settings.ExtraScanFolders)
        {
            if (string.IsNullOrWhiteSpace(f.Pattern)) continue;
            string label = string.IsNullOrWhiteSpace(f.Label) ? "Extra folder" : f.Label.Trim();
            foreach (var path in PatternScan.Matches(f.Pattern, c.Env))
            {
                if (f.IdleDays > 0)
                {
                    var look = TreeInspector.Inspect(path, null, null, c.Env.MountPoints(), c.Env.Uid, default);
                    if (Age(c, look.Newest) < f.IdleDays) continue;
                }
                spots.Add(new Spot(path, $"{label}: {PatternScan.Tail(f.Pattern, path)}", false));
            }
        }
        return spots;
    }

    // ---- places that need the password: only measured -----------------------------------------------------------------

    static IEnumerable<Spot> SystemPart(CleanContext c, string name, params string[] dirs) =>
        Existing(dirs.Select(d => new Spot(c.Env.SystemRoot + d, $"{name} ({d})", false)));

    static IEnumerable<Spot> OldSnaps(CleanContext c)
    {
        var dir = c.Env.SystemRoot + "/var/lib/snapd/snaps";
        var spots = new List<Spot>();
        foreach (var file in LinuxFs.ListNames(dir))
        {
            var m = Regex.Match(file, @"^(?<name>.+)_(?<rev>x?\d+)\.snap\z");
            if (!m.Success) continue;
            // only a version that is certainly not the one in use
            var current = LinuxFs.ReadLink($"{c.Env.SystemRoot}/snap/{m.Groups["name"].Value}/current")
                          ?? LinuxFs.ReadLink($"{c.Env.SystemRoot}/var/lib/snapd/snap/{m.Groups["name"].Value}/current");
            if (current == null || LinuxEnv.NameOf(current.TrimEnd('/')) == m.Groups["rev"].Value) continue;
            spots.Add(new Spot(dir + "/" + file, $"{m.Groups["name"].Value}, old version {m.Groups["rev"].Value}", false));
        }
        return spots;
    }
}
