using System.Text.Json;
using System.Text.RegularExpressions;
using QuickSweep.Native;

namespace QuickSweep.Core;

/// <summary>
/// The games that are running. A launch wrapper says it best: Steam starts every game under "reaper SteamLaunch AppId=N" and Lutris under
/// "lutris-wrapper: name", and both adopt orphans, so their descendants are the game. Otherwise a program that lives in a game folder
/// (Heroic, itch, Bottles, ~/Games, the settings) or a Minecraft Java process. Launchers, installers, shader compiling and anti-cheat
/// helpers are not games.
/// </summary>
internal static class Games
{
    /// <param name="Root">the wrapper the session hangs on; null when the game is just a process in a game folder</param>
    /// <param name="Main">the biggest game process</param>
    public sealed record Running(string Key, string Name, ProcInfo? Root, ProcInfo Main, string Path, string Exe, HashSet<int> Pids);

    /// <summary>Same bar as on Windows for a program that is only known by its folder: real games are big, helpers are small.</summary>
    const long BigEnough = 150L * 1024 * 1024;

    static readonly Regex Helper = new(
        @"^(steam|steamwebhelper|steamservice|gameoverlayui|reaper|proton|fossilize[_-]replay|wineserver|winedevice|services|plugplay|explorer|rpcss|svchost|conhost|tabtip|winemenubuilder|wineboot|rundll32|start|cmd|xalia" +
        @"|heroic|lutris|lutris-wrapper|bottles|bottles-cli|itch|butler|prismlauncher|multimc|minecraft-launcher|legendary|gogdl|nile|comet|umu-run|pv-\S+|srt-\S+|pressure-vessel\S*|steam-runtime\S*|bwrap|gamemoderun|gamescope\S*|mangohud" +
        @"|sh|bash|dash|zsh|env|python[\d.]*|setup\S*|install|installer|unins\S*|uninstall\S*|vcredist\S*|vc_redist\S*|dxsetup|dotnetfx\S*|oalinst|iscriptevaluator|msiexec|\S*crashhandler\S*|crashreportclient|easyanticheat\S*|eac\S*launcher|beservice\S*|battleye\S*|\S*anticheat\S*)(\.exe)?$",
        RegexOptions.IgnoreCase);

    static readonly string[] MinecraftMains =
    {
        "net.minecraft.client.main.Main", "net.fabricmc.loader.impl.launch.knot.KnotClient", "org.quiltmc.loader.impl.launch.knot.KnotClient",
        "cpw.mods.bootstraplauncher.BootstrapLauncher", "net.minecraftforge.bootstrap.ForgeBootstrap", "org.prismlauncher.EntryPoint", "net.minecraft.launchwrapper.Launch"
    };

    static AppSettings? _settings;
    static int _settingsVersion = -1;

    /// <param name="settings">null: the settings the watcher last used, so the app grouping sees the same folders</param>
    public static List<Running> Find(List<ProcInfo> procs, AppSettings? settings)
    {
        if (_settingsVersion != Host.Version) { _settingsVersion = Host.Version; _settings = null; }
        settings = _settings = settings ?? _settings;
        var found = new List<Running>();
        var children = procs.GroupBy(p => p.ParentPid).ToDictionary(g => g.Key, g => g.ToList());
        var claimed = new HashSet<int>();

        foreach (var p in procs)
        {
            // only these names are worth a look at the command line ("python3": Lutris without the setproctitle library)
            if (p.Name != "reaper" && !p.Name.StartsWith("lutris") && !p.Name.StartsWith("python")) continue;
            var args = ProcDetails.Of(p).Args;
            string? key = null, name = null;
            if (p.Name == "reaper" && args.Contains("SteamLaunch"))
            {
                var id = args.FirstOrDefault(a => a.StartsWith("AppId="))?[6..];
                if (id == null) continue;
                key = "steam:" + id;
                name = Steam.NameOfApp(id) ?? FolderName(args) ?? (args.Skip(1).SkipWhile(a => a != "--").Skip(1).FirstOrDefault() is { } cmd ? Stem(cmd) : null) ?? "Steam game";
            }
            else if (LutrisTitle(args) is { } title) { key = "lutris:" + title; name = title; }
            if (key == null) continue;

            var tree = new List<ProcInfo>();
            Walk(p, children, tree, 0);
            if (Biggest(tree) is not { } main) continue;                   // only the launcher's own helpers so far
            var pids = tree.Select(t => t.Pid).Append(p.Pid).ToHashSet();
            claimed.UnionWith(pids);
            found.Add(Make(key, name!, p, main, pids));
        }

        var folders = Folders(settings);
        var byFolder = new Dictionary<string, (string name, List<ProcInfo> procs)>();
        foreach (var p in procs)
        {
            if (claimed.Contains(p.Pid)) continue;
            var d = ProcDetails.Of(p);
            if (p.Name == "java" && d.Args.Any(a => MinecraftMains.Contains(a)))
            {
                if (!byFolder.TryGetValue("minecraft", out var mc)) byFolder["minecraft"] = mc = ("Minecraft", new());
                mc.procs.Add(p);
                continue;
            }
            // a launcher tree has no size limit, a folder does: the small things in a game folder are tools
            if (p.PrivateWs < BigEnough || IsHelper(d.Program)) continue;
            if (Match(d, folders) is not { } hit) continue;
            if (!byFolder.TryGetValue(hit.key, out var g)) byFolder[hit.key] = g = (hit.name, new());
            g.procs.Add(p);
        }
        foreach (var (key, g) in byFolder)
        {
            var tree = new List<ProcInfo>();
            foreach (var p in g.procs) { tree.Add(p); Walk(p, children, tree, 0); }
            var main = g.procs.MaxBy(p => p.PrivateWs);
            found.Add(Make(key, g.name, null, main, tree.Select(t => t.Pid).ToHashSet()));
        }
        return found;
    }

    static Running Make(string key, string name, ProcInfo? root, ProcInfo main, HashSet<int> pids)
    {
        var d = ProcDetails.Of(main);
        var path = d.Args.Length > 0 && ProcDetails.IsWindowsPath(d.Args[0]) ? WinePath(d.Args[0]) : d.Exe ?? (d.Args.Length > 0 ? d.Args[0] : main.Name);
        return new Running(key, name, root, main, path, d.Program, pids);
    }

    public static bool IsHelper(string program) => Helper.IsMatch(program);

    static void Walk(ProcInfo p, Dictionary<int, List<ProcInfo>> children, List<ProcInfo> into, int depth)
    {
        if (depth > 32 || !children.TryGetValue(p.Pid, out var kids)) return;
        foreach (var k in kids)
        {
            if (k.Pid == p.Pid || into.Any(x => x.Pid == k.Pid)) continue;
            into.Add(k);
            Walk(k, children, into, depth + 1);
        }
    }

    /// <summary>The biggest process of a launcher tree that is the game and not one of its helpers or Wine's own programs.</summary>
    static ProcInfo? Biggest(List<ProcInfo> tree)
    {
        ProcInfo? best = null;
        foreach (var p in tree)
        {
            var d = ProcDetails.Of(p);
            if (IsHelper(d.Program)) continue;
            var first = d.Args.Length > 0 ? d.Args[0] : "";
            if (first.StartsWith(@"C:\windows\", StringComparison.OrdinalIgnoreCase)) continue;
            if (d.Args.Any(a => a.Contains("iscriptevaluator", StringComparison.OrdinalIgnoreCase))) continue;
            if (best == null || p.PrivateWs > best.Value.PrivateWs) best = p;
        }
        return best;
    }

    static string? LutrisTitle(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            // setproctitle: "lutris-wrapper: Title"; without it: python3 .../lutris-wrapper Title ...
            if (args[i].StartsWith("lutris-wrapper: ")) return args[i]["lutris-wrapper: ".Length..].Trim();
            if (i < 3 && Host.Leaf(args[i]) == "lutris-wrapper" && i + 1 < args.Length) return args[i + 1];
        }
        return null;
    }

    static string? FolderName(string[] args)
    {
        foreach (var a in args)
        {
            int i = a.IndexOf("/steamapps/common/", StringComparison.Ordinal);
            if (i < 0) continue;
            var dir = a[(i + "/steamapps/common/".Length)..].Split('/')[0];
            if (dir.Length > 0 && !IsSteamTool(dir)) return Steam.NameOfFolder(a[..(i + "/steamapps/common/".Length)] + dir) ?? dir;
        }
        return null;
    }

    static bool IsSteamTool(string dir) => dir.StartsWith("Proton") || dir.StartsWith("SteamLinuxRuntime") || dir == "Steamworks Shared";

    static string Stem(string path)
    {
        var leaf = ProcDetails.WindowsLeaf(path);
        int dot = leaf.LastIndexOf('.');
        return dot > 0 ? leaf[..dot] : leaf;
    }

    /// <summary>"Z:\home\ann\Games\x.exe" is "/home/ann/Games/x.exe"; other drive letters are Wine's own and stay as they are.</summary>
    static string WinePath(string windows)
        => windows.Length > 2 && (windows[0] is 'Z' or 'z') && windows[1] == ':' ? windows[2..].Replace('\\', '/') : windows;

    // ---- game folders -------------------------------------------------------------------------------------------------------

    /// <param name="Name">null: the game is the first folder below <paramref name="Path"/></param>
    sealed record GameFolder(string Path, string? Name);

    static List<GameFolder> _folders = new();
    static DateTime _foldersLoaded = DateTime.MinValue;
    static int _foldersVersion = -1;
    static string _foldersExtra = "";

    static List<GameFolder> Folders(AppSettings? settings)
    {
        var extra = string.Join('\n', settings?.ExtraGameFolders ?? new());
        if (_foldersVersion == Host.Version && extra == _foldersExtra && DateTime.UtcNow - _foldersLoaded < TimeSpan.FromMinutes(2)) return _folders;
        _foldersVersion = Host.Version; _foldersLoaded = DateTime.UtcNow; _foldersExtra = extra;
        var home = Host.Home;
        var list = new List<GameFolder>();
        void Root(string path) { if (path.Length > 1) list.Add(new(path.TrimEnd('/'), null)); }
        void Game(string? path, string? name) { if (path is { Length: > 1 }) list.Add(new(path.TrimEnd('/'), name is { Length: > 0 } ? name : Host.Leaf(path))); }

        // one game each, by name
        foreach (var config in new[] { home + "/.config/heroic", home + "/.var/app/com.heroicgameslauncher.hgl/config/heroic" })
        {
            Installed(config + "/legendaryConfig/legendary/installed.json", Game);
            Installed(config + "/gog_store/installed.json", Game);
            Installed(config + "/nile_config/nile/installed.json", Game);
        }
        Installed(home + "/.config/legendary/installed.json", Game);

        // folders whose subfolders are games
        foreach (var f in settings?.ExtraGameFolders ?? new())
            if (!string.IsNullOrWhiteSpace(f)) Root(f.Trim().StartsWith("~/") ? home + f.Trim()[1..] : f.Trim());
        Root(home + "/Games/Heroic");
        Root(home + "/.config/itch/apps");
        Root(home + "/.var/app/io.itch.itch/config/itch/apps");
        foreach (var bottles in new[] { home + "/.local/share/bottles/bottles", home + "/.var/app/com.usebottles.bottles/data/bottles/bottles" }) Root(bottles);
        Root(home + "/Games");
        foreach (var lib in Steam.Libraries) Root(lib + "/steamapps/common");
        // the most specific folder wins
        return _folders = list.OrderByDescending(f => f.Path.Length).ToList();
    }

    /// <summary>Heroic and Legendary: {"id": {title, install_path}}, {"installed": [{appName, install_path}]} or [{id, path}].</summary>
    static void Installed(string file, Action<string?, string?> add)
    {
        var text = Host.ReadText(file, 2_000_000);
        if (text == null) return;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("installed", out var list)) root = list;
            IEnumerable<JsonElement> items = root.ValueKind switch
            {
                JsonValueKind.Array => root.EnumerateArray(),
                JsonValueKind.Object => root.EnumerateObject().Select(o => o.Value),
                _ => Array.Empty<JsonElement>()
            };
            foreach (var item in items)
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string? Str(string name) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                add(Str("install_path") ?? Str("path"), Str("title"));
            }
        }
        catch { }
    }

    static (string key, string name)? Match(ProcDetails d, List<GameFolder> folders)
    {
        var args = d.Args;
        var first = args.Length > 0 ? args[0] : "";
        // a Windows program under Wine: its path is in the command line, the binary is Wine's
        var candidates = new List<string>();
        if (ProcDetails.IsWindowsPath(first))
        {
            candidates.Add(WinePath(first));
            // a path inside the prefix ("C:\Program Files\...") says nothing about where the prefix is: the environment does
            if (first[0] is 'C' or 'c' && d.Environment("WINEPREFIX") is { Length: > 1 } prefix)
                candidates.Add(prefix.TrimEnd('/') + "/drive_c" + first[2..].Replace('\\', '/'));
            if (first.StartsWith(@"C:\windows\", StringComparison.OrdinalIgnoreCase)) return null;
        }
        else
        {
            if (d.Exe is { } exe) candidates.Add(exe);
            if (first.StartsWith('/')) candidates.Add(first);
        }
        foreach (var path in candidates)
            foreach (var f in folders)
            {
                if (path.Length <= f.Path.Length + 1 || path[f.Path.Length] != '/' || !path.StartsWith(f.Path, StringComparison.Ordinal)) continue;
                if (f.Name != null) return ("folder:" + f.Path, f.Name);
                var rest = path[(f.Path.Length + 1)..].Split('/');
                var dir = rest.Length > 1 ? rest[0] : Stem(rest[0]);
                if (IsSteamTool(dir)) return null;
                if (f.Path.EndsWith("/bottles/bottles", StringComparison.Ordinal)) return ("folder:" + path, Stem(path));
                if (f.Path.EndsWith("/steamapps/common", StringComparison.Ordinal))
                    return ("folder:" + f.Path + "/" + dir, Steam.NameOfFolder(f.Path + "/" + dir) ?? dir);
                return ("folder:" + f.Path + "/" + dir, dir);
            }
        return null;
    }
}
