using QuickSweep.Core;
using Xunit;

namespace QuickSweep.Linux.Tests.SystemParts;

/// <summary>
/// Command lines as the launchers write them: Steam's "reaper SteamLaunch AppId=N -- ..." and Proton chain, libraryfolders.vdf and
/// appmanifest_*.acf (Valve's KeyValues files), lutris-wrapper (share/lutris/bin/lutris-wrapper: setproctitle("lutris-wrapper: " + title)),
/// Heroic's installed.json files, Prism Launcher's EntryPoint.
/// </summary>
[Collection("system")]
public class GameTests : IDisposable
{
    readonly Fixture _f = new();
    public void Dispose() => _f.Dispose();

    const long Mb = 1024;                      // process sizes are written in kB
    const string Steam = "/home/ann/.local/share/Steam";

    void Libraries(string root, params string[] more)
    {
        var all = new[] { root }.Concat(more).ToArray();
        var vdf = "\"libraryfolders\"\n{\n" + string.Concat(all.Select((p, i) => $"\t\"{i}\"\n\t{{\n\t\t\"path\"\t\t\"{p}\"\n\t\t\"label\"\t\t\"\"\n\t\t\"apps\"\n\t\t{{\n\t\t\t\"228980\"\t\t\"0\"\n\t\t}}\n\t}}\n")) + "}\n";
        _f.File(root + "/steamapps/libraryfolders.vdf", vdf);
        foreach (var p in all) _f.Dir(p + "/steamapps/common");
    }

    void Manifest(string library, int id, string name, string dir)
        => _f.File($"{library}/steamapps/appmanifest_{id}.acf", $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{id}\"\n\t\"Universe\"\t\t\"1\"\n\t\"name\"\t\t\"{name}\"\n\t\"installdir\"\t\t\"{dir}\"\n}}\n");

    void Reaper(int pid, int appId, params string[] command)
        => _f.Proc(pid, "reaper", exe: Steam + "/ubuntu12_32/reaper", rssKb: 2 * Mb,
            args: new[] { Steam + "/ubuntu12_32/reaper", "SteamLaunch", "AppId=" + appId, "--" }.Concat(command).ToArray());

    GameWatcher Watch(out List<string> log, AppSettings? settings = null)
    {
        var events = log = new();
        var w = new GameWatcher(settings ?? new AppSettings());
        w.Started += g => events.Add("start " + g.Name);
        w.Ended += g => events.Add("end " + g.Name);
        return w;
    }

    void Tick(GameWatcher w) => w.Tick(_f.Procs(), 0);

    [Fact]
    public void NativeSteamGameFromASecondLibrary()
    {
        Libraries(Steam, "/mnt/games/SteamLibrary");
        Manifest("/mnt/games/SteamLibrary", 620, "Portal 2", "Portal 2");
        var w = Watch(out var log);
        _f.Proc(10, "steam", exe: Steam + "/ubuntu12_32/steam", rssKb: 400 * Mb);
        _f.Proc(11, "steamwebhelper", parent: 10, exe: Steam + "/ubuntu12_64/steamwebhelper", rssKb: 500 * Mb);
        Tick(w);
        Assert.Null(w.Current);

        var game = "/mnt/games/SteamLibrary/steamapps/common/Portal 2/portal2_linux";
        Reaper(20, 620, "/mnt/games/SteamLibrary/steamapps/common/Portal 2/portal2.sh", "-steam");
        _f.Proc(21, "portal2.sh", parent: 20, exe: "/usr/bin/bash", args: new[] { "/bin/bash", "portal2.sh", "-steam" });
        _f.Proc(22, "portal2_linux", parent: 21, exe: game, rssKb: 90 * Mb);             // a small game is still a game
        Tick(w);
        Assert.Equal("Portal 2", w.Current!.Name);
        Assert.Equal((22, "portal2_linux", game, false), (w.Current.Pid, w.Current.ExeName, w.Current.Path, w.Current.ByFullscreen));

        // the game restarts itself: the wrapper is still there, so it is the same session
        _f.Delete("/proc/22");
        Tick(w);
        Assert.NotNull(w.Current);
        _f.Delete("/proc/21"); _f.Delete("/proc/20");
        Tick(w);
        Assert.Null(w.Current);
        Assert.Equal(new[] { "start Portal 2", "end Portal 2" }, log);
    }

    [Fact]
    public void ProtonGameWithItsWineProcesses()
    {
        Libraries(Steam);
        Manifest(Steam, 1245620, "ELDEN RING", "ELDEN RING");
        var proton = Steam + "/steamapps/common/Proton - Experimental/proton";
        Reaper(20, 1245620, Steam + "/steamapps/common/SteamLinuxRuntime_sniper/_v2-entry-point", "--verb=waitforexitandrun", "--",
            proton, "waitforexitandrun", Steam + "/steamapps/common/ELDEN RING/Game/eldenring.exe");
        _f.Proc(21, "pv-bwrap", parent: 20, exe: "/usr/libexec/pv-bwrap", rssKb: 5 * Mb);
        _f.Proc(22, "python3", parent: 21, exe: "/usr/bin/python3.11", args: new[] { "python3", proton, "waitforexitandrun" });
        _f.Proc(23, "wineserver", parent: 20, exe: Steam + "/steamapps/common/Proton - Experimental/files/bin/wineserver", rssKb: 30 * Mb);
        _f.Proc(24, "services.exe", parent: 20, args: new[] { "C:\\windows\\system32\\services.exe" }, rssKb: 40 * Mb);
        _f.Proc(25, "explorer.exe", parent: 20, args: new[] { "C:\\windows\\system32\\explorer.exe", "/desktop" }, rssKb: 40 * Mb);

        var w = Watch(out _);
        Tick(w);
        Assert.Null(w.Current);                              // Wine is up, the game is not

        _f.Proc(26, "eldenring.exe", parent: 20, args: new[] { "Z:\\home\\ann\\.local\\share\\Steam\\steamapps\\common\\ELDEN RING\\Game\\eldenring.exe" }, rssKb: 3000 * Mb);
        Tick(w);
        Assert.Equal("ELDEN RING", w.Current!.Name);
        Assert.Equal((26, "eldenring.exe"), (w.Current.Pid, w.Current.ExeName));
        Assert.Equal(Steam + "/steamapps/common/ELDEN RING/Game/eldenring.exe", w.Current.Path);

        var groups = ProcessInsight.Group(_f.Procs()).ToDictionary(g => g.Name);
        Assert.Equal(26, groups["ELDEN RING"].Procs.MaxBy(p => p.PrivateWs).Pid);
    }

    [Fact]
    public void InstallScriptsAndShaderCompilingAreNotAGame()
    {
        Libraries(Steam);
        Reaper(20, 440, Steam + "/steamapps/common/Proton 9.0/proton", "run", "C:\\Program Files (x86)\\Steam\\legacycompat\\iscriptevaluator.exe");
        _f.Proc(21, "iscriptevaluato", parent: 20, args: new[] { "C:\\Program Files (x86)\\Steam\\legacycompat\\iscriptevaluator.exe", "legacycompat/evaluatorscript.vdf" }, rssKb: 60 * Mb);
        _f.Proc(22, "vc_redist.x64.e", parent: 21, args: new[] { "C:\\dl\\vc_redist.x64.exe", "/q" }, rssKb: 30 * Mb);
        _f.Proc(30, "fossilize_repla", exe: Steam + "/ubuntu12_64/fossilize_replay", rssKb: 700 * Mb);
        _f.Proc(31, "EasyAntiCheat", exe: Steam + "/steamapps/common/Game/EasyAntiCheat/easyanticheat.exe", rssKb: 300 * Mb);
        var w = Watch(out var log);
        Tick(w);
        Assert.Null(w.Current);
        Assert.Empty(log);
    }

    [Fact]
    public void FlatpakSteamLibraryIsFound()
    {
        var flat = "/home/ann/.var/app/com.valvesoftware.Steam/.local/share/Steam";
        Libraries(flat);
        Manifest(flat, 105600, "Terraria", "Terraria");
        _f.Proc(20, "reaper", exe: "/app/reaper", args: new[] { "reaper", "SteamLaunch", "AppId=105600", "--", flat + "/steamapps/common/Terraria/Terraria.bin.x86_64" });
        _f.Proc(21, "Terraria.bin.x8", parent: 20, exe: flat + "/steamapps/common/Terraria/Terraria.bin.x86_64", rssKb: 500 * Mb);
        var w = Watch(out _);
        Tick(w);
        Assert.Equal("Terraria", w.Current!.Name);
    }

    [Fact]
    public void LutrisWrapperNamesTheGame()
    {
        _f.Proc(20, "lutris-wrapper:", exe: "/usr/bin/python3.14", args: new[] { "lutris-wrapper: Diablo II" });
        _f.Proc(21, "wine64-preloade", parent: 20, exe: "/usr/bin/wine64-preloader", args: new[] { "C:\\Program Files\\Diablo II\\Game.exe" }, rssKb: 200 * Mb);
        var w = Watch(out _);
        Tick(w);
        Assert.Equal("Diablo II", w.Current!.Name);
        _f.Delete("/proc/20"); _f.Delete("/proc/21");
        Tick(w);
        Assert.Null(w.Current);
    }

    [Fact]
    public void LutrisWithoutSetproctitle()
    {
        _f.Proc(20, "python3", exe: "/usr/bin/python3.14", args: new[] { "/usr/bin/python3", "/usr/share/lutris/bin/lutris-wrapper", "Braid", "0", "0", "/home/ann/Games/braid/start.sh" });
        _f.Proc(21, "braid", parent: 20, exe: "/home/ann/Games/braid/braid.x86_64", rssKb: 80 * Mb);
        var w = Watch(out _);
        Tick(w);
        Assert.Equal("Braid", w.Current!.Name);
    }

    [Fact]
    public void HeroicGameUnderWine()
    {
        _f.File("/home/ann/.config/heroic/legendaryConfig/legendary/installed.json",
            "{\"Sugar\":{\"app_name\":\"Sugar\",\"title\":\"Rocket Game\",\"install_path\":\"/home/ann/Games/Heroic/rocketgame\",\"executable\":\"Binaries/Win64/RocketGame.exe\"}}");
        _f.Proc(20, "heroic", exe: "/opt/Heroic/heroic", rssKb: 300 * Mb);
        _f.Proc(30, "RocketGame.exe", parent: 20, exe: "/home/ann/.config/heroic/tools/wine/bin/wine64-preloader",
            args: new[] { "Z:\\home\\ann\\Games\\Heroic\\rocketgame\\Binaries\\Win64\\RocketGame.exe" }, rssKb: 1500 * Mb);
        var w = Watch(out _);
        Tick(w);
        Assert.Equal("Rocket Game", w.Current!.Name);
    }

    [Fact]
    public void SettingsFolderItchAndSmallTools()
    {
        var s = new AppSettings { ExtraGameFolders = { "/mnt/my games" } };
        _f.Proc(20, "Celeste.bin", exe: "/mnt/my games/Celeste/Celeste.bin.x86_64", rssKb: 600 * Mb);
        _f.Proc(21, "tool", exe: "/mnt/my games/Celeste/tools/mapviewer", rssKb: 20 * Mb);       // too small to be the game
        var w = Watch(out _, s);
        Tick(w);
        Assert.Equal("Celeste", w.Current!.Name);
        _f.Delete("/proc/20");
        Tick(w);
        Assert.Null(w.Current);

        _f.Proc(40, "game", exe: "/home/ann/.config/itch/apps/tiny-island/game.x86_64", rssKb: 400 * Mb);
        Tick(w);
        Assert.Equal("tiny-island", w.Current!.Name);
    }

    [Fact]
    public void BottlesByItsPrefix()
    {
        var prefix = "/home/ann/.local/share/bottles/bottles/Gaming";
        _f.Proc(20, "Old.exe", exe: "/usr/bin/wine64-preloader", args: new[] { "C:\\Program Files\\Old\\OldGame.exe" }, rssKb: 500 * Mb);
        _f.File("/proc/20/environ", "HOME=/home/ann\0WINEPREFIX=" + prefix + "\0PATH=/usr/bin\0");
        var w = Watch(out _);
        Tick(w);
        Assert.Equal("OldGame", w.Current!.Name);
    }

    [Fact]
    public void MinecraftThroughPrism()
    {
        _f.Proc(10, "prismlauncher", exe: "/usr/bin/prismlauncher", rssKb: 200 * Mb);
        _f.Proc(20, "java", parent: 10, exe: "/usr/lib/jvm/java-21/bin/java", rssKb: 2000 * Mb,
            args: new[] { "/usr/lib/jvm/java-21/bin/java", "-Xmx4G", "-cp", "/home/ann/.local/share/PrismLauncher/libraries/x.jar", "org.prismlauncher.EntryPoint" });
        _f.Proc(30, "java", exe: "/usr/lib/jvm/java-21/bin/java", args: new[] { "java", "-jar", "server.jar" }, rssKb: 900 * Mb);
        var w = Watch(out _);
        Tick(w);
        Assert.Equal(("Minecraft", 20), (w.Current!.Name, w.Current.Pid));
    }

    [Fact]
    public void OrdinaryProgramsAreNoGame()
    {
        _f.Proc(10, "firefox", exe: "/usr/lib64/firefox/firefox", rssKb: 2000 * Mb);
        _f.Proc(11, "blender", exe: "/usr/bin/blender", rssKb: 4000 * Mb);
        var w = Watch(out _);
        Tick(w);
        Assert.Null(w.Current);
    }

    [Fact]
    public void OldAndNewLibraryFileFormats()
    {
        Assert.Equal(new[] { "/a b", "/c" }, Core.Steam.LibraryPaths("\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"/a b\"\n\t\t\"contentid\"\t\t\"123\"\n\t}\n\t\"ContentStatsID\"\t\t\"123\"\n\t\"1\"\t\t\"/c\"\n}"));
    }
}
