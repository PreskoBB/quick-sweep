using System.Text;
using QuickSweep.Core;
using QuickSweep.Native;
using Xunit;

namespace QuickSweep.Linux.Tests.SystemParts;

/// <summary>/proc/PID/stat and status as proc(5) describes them; cgroup names as systemd's desktop environment convention writes them.</summary>
[Collection("system")]
public class ProcessTests : IDisposable
{
    readonly Fixture _f = new();
    readonly List<int> _signalled = new();
    readonly Func<int, bool> _terminate = ProcessInsight.Terminate;
    public ProcessTests() { ProcessInsight.Terminate = pid => { _signalled.Add(pid); return true; }; }
    public void Dispose() { ProcessInsight.Terminate = _terminate; _f.Dispose(); }

    [Theory]
    [InlineData("1234 (firefox) S 1 1234 1234 0 -1 4194304 10 0 0 0 250 50 0 0 20 0 80 0 5555 100 200", "firefox", 1, 300, 80, 5555)]
    [InlineData("77 (tmux: server) S 1 77 77 0 -1 4194304 0 0 0 0 1 2 0 0 20 0 1 0 42 0 0", "tmux: server", 1, 3, 1, 42)]
    [InlineData("8 (a) b) (c) R 7 8 8 0 -1 0 0 0 0 0 3 4 0 0 20 0 2 0 9 0 0", "a) b) (c", 7, 7, 2, 9)]
    public void StatLinesWithSpacesAndBrackets(string line, string name, int parent, long ticks, int threads, long start)
    {
        Assert.True(ProcessTable.TryParseStat(Encoding.UTF8.GetBytes(line + "\n"), out var s));
        Assert.Equal((name, parent, ticks, threads, start), (s.Name, s.Parent, s.Ticks, s.Threads, s.Start));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12 (cut")]
    [InlineData("12 (x) S 1 2")]
    public void CutOffStatIsNotAProcess(string line) => Assert.False(ProcessTable.TryParseStat(Encoding.UTF8.GetBytes(line), out _));

    [Fact]
    public void OnePassOverProc()
    {
        _f.Proc(100, "game", parent: 1, rssKb: 2000, shmemKb: 300, swapKb: 700, ticks: 450);
        _f.Proc(2, "kthreadd", parent: 0, kernel: true);
        _f.Proc(57, "kworker/0:1", parent: 2, kernel: true);
        _f.File("/proc/200/stat", "200 (gone) S 1 200 200 0 -1 4194304 0 0 0 0 0 0 0 0 20 0 1 0 1200 0 0\n");   // its status vanished
        _f.Dir("/proc/300");                                                                              // nothing left at all
        _f.Dir("/proc/self").Dir("/proc/sys").File("/proc/meminfo", "MemTotal: 1 kB\n");

        var procs = _f.Procs().OrderBy(p => p.Pid).ToList();
        Assert.Equal(new[] { 2, 57, 100 }, procs.Select(p => p.Pid));
        var g = procs[2];
        Assert.Equal(("game", 1, 2300L * 1024, 3000L * 1024, 450L * 100_000, 1100L), (g.Name, g.ParentPid, g.PrivateWs, g.Commit, g.CpuTime, g.CreateTime));
        Assert.Equal(0, procs[1].PrivateWs);
        Assert.Equal(1100, ProcessTable.StartTime(100));
        Assert.Equal(-1, ProcessTable.StartTime(999));

        var again = ProcessTable.Read(out var threads).Single(p => p.Pid == 100);
        Assert.Equal(g.CreateTime, again.CreateTime);
        Assert.Equal((0, 0), threads);
    }

    // ---- grouping ---------------------------------------------------------------------------------------------------

    void Desktop(string id, string name, string exec, string extra = "")
        => _f.File($"/usr/share/applications/{id}.desktop", $"[Desktop Entry]\nType=Application\nName={name}\nName[el]={name} ΕΛ\nExec={exec}\nIcon={id}\n{extra}");

    const string App = "/user.slice/user-1000.slice/user@1000.service/app.slice/";

    [Fact]
    public void BrowserIsOneRowUnderItsName()
    {
        Desktop("org.mozilla.firefox", "Firefox", "firefox %u");
        _f.Proc(10, "firefox", exe: "/usr/lib64/firefox/firefox", rssKb: 400_000, cgroup: App + "app-gnome-org.mozilla.firefox-10.scope");
        _f.Proc(11, "Isolated Web Co", parent: 10, exe: "/usr/lib64/firefox/firefox", rssKb: 300_000, cgroup: App + "app-gnome-org.mozilla.firefox-10.scope");
        _f.Proc(12, "Web Content", parent: 10, exe: "/usr/lib64/firefox/firefox", rssKb: 100_000);      // no systemd scope at all

        var g = Assert.Single(ProcessInsight.Group(_f.Procs()));
        Assert.Equal("Firefox", g.Name);
        Assert.Equal(3, g.Count);
        Assert.Equal(800_000L * 1024, g.PrivateBytes);
        Assert.False(g.Protected);
        Assert.Equal("org.mozilla.firefox", ProcessInsight.IconName(g));
        Assert.Equal("/usr/lib64/firefox/firefox", g.ExePath);
    }

    [Fact]
    public void FlatpakSnapAndScopesUseTheApplicationName()
    {
        Desktop("com.spotify.Client", "Spotify", "/usr/bin/flatpak run com.spotify.Client");
        _f.File("/var/lib/snapd/desktop/applications/slack_slack.desktop", "[Desktop Entry]\nType=Application\nName=Slack\nExec=env BAMF_DESKTOP_FILE_HINT=/x /snap/bin/slack %U\n");
        Desktop("code", "Visual Studio Code", "/usr/share/code/code %F");
        _f.Proc(20, "spotify", exe: "/app/extra/bin/spotify", cgroup: App + "app-flatpak-com.spotify.Client-4242.scope");
        _f.Proc(21, "helper", exe: "/usr/bin/bwrap", cgroup: App + "app-flatpak-com.spotify.Client-4242.scope");
        _f.Proc(30, "slack", exe: "/snap/slack/150/usr/lib/slack/slack", cgroup: App + "snap.slack.slack-1f2e.scope");
        _f.Proc(40, "code", exe: "/usr/share/code/code", cgroup: App + "app-code-1234.scope");
        _f.Proc(41, "rust-analyzer", parent: 40, exe: "/home/ann/.vscode/extensions/ra/rust-analyzer", cgroup: App + "app-code-1234.scope");
        _f.Proc(50, "tool", exe: "/opt/x/tool", cgroup: App + "app-flatpak-io.github.nameless_app-1.scope");

        var names = ProcessInsight.Group(_f.Procs()).ToDictionary(g => g.Name, g => g.Count);
        Assert.Equal(2, names["Spotify"]);
        Assert.Equal(1, names["Slack"]);
        Assert.Equal(2, names["Visual Studio Code"]);        // what an application starts belongs to it
        Assert.Equal(1, names["Nameless_app"]);
    }

    [Fact]
    public void WhatRunsInATerminalIsItsOwnProgram()
    {
        Desktop("org.kde.konsole", "Konsole", "konsole", "Categories=Qt;KDE;System;TerminalEmulator;\n");
        var scope = App + "app-org.kde.konsole-900.scope";
        _f.Proc(900, "konsole", exe: "/usr/bin/konsole", cgroup: scope);
        _f.Proc(901, "bash", parent: 900, exe: "/usr/bin/bash", cgroup: scope);
        _f.Proc(902, "cargo", parent: 901, exe: "/usr/bin/cargo", rssKb: 900_000, cgroup: scope);
        _f.Proc(903, "python3", parent: 901, exe: "/usr/bin/python3.14", args: new[] { "python3", "/home/ann/tools/backup.py" }, cgroup: scope);

        var names = ProcessInsight.Group(_f.Procs()).Select(g => g.Name).OrderBy(n => n).ToList();
        Assert.Equal(new[] { "Konsole", "backup", "bash", "cargo" }.OrderBy(n => n), names);
    }

    [Theory]
    [InlineData("app-gnome-org.gnome.Terminal-1234.scope", "org.gnome.Terminal", false)]
    [InlineData("app-org.kde.kate@autostart.service", "org.kde.kate", false)]
    [InlineData("app-flatpak-org.mozilla.firefox-12345.scope", "org.mozilla.firefox", true)]
    [InlineData("app-gnome-geoclue\\x2ddemo\\x2dagent@abc123.service", "geoclue-demo-agent", false)]
    [InlineData("app-KDE-discover-77.scope", "discover", false)]          // KDE is the launcher
    [InlineData("app-nextcloud@autostart.service", "nextcloud", false)]
    [InlineData("app-org.gnome.Terminal.slice/vte-spawn-aaaa.scope", "org.gnome.Terminal", false)]
    [InlineData("snap.firefox.firefox-0f0f.scope", "firefox", true)]
    [InlineData("session-2.scope", null, false)]
    public void CgroupNames(string unit, string? id, bool packaged)
    {
        var (got, p) = ProcessInsight.AppId(App + unit);
        Assert.Equal((id, packaged), (got, p));
    }

    [Fact]
    public void TheSessionAndOtherPeoplesProcessesAreNeverEnded()
    {
        _f.Proc(1, "systemd", parent: 0, exe: null, args: new[] { "/usr/lib/systemd/systemd", "--switched-root" }, uid: 0);
        _f.Proc(2, "kthreadd", parent: 0, kernel: true, uid: 0);
        _f.Proc(3, "kworker/u8:0", parent: 2, kernel: true, uid: 0);
        _f.Proc(500, "sh", exe: "/usr/bin/bash", args: new[] { "/bin/sh", "-c", "exec sway" });     // started the compositor
        _f.Proc(501, "sway", parent: 500, exe: "/usr/bin/sway");
        _f.Proc(600, "pipewire", exe: "/usr/bin/pipewire");
        _f.Proc(601, "gnome-shell", exe: "/usr/bin/gnome-shell");
        _f.Proc(700, "sshd", uid: 0, args: new[] { "sshd: /usr/sbin/sshd [listener]" });
        _f.Proc(701, "mariadbd", uid: 27, args: new[] { "/usr/libexec/mariadbd" });
        _f.Proc(800, "gimp", exe: "/usr/bin/gimp");

        var groups = ProcessInsight.Group(_f.Procs()).ToDictionary(g => g.Name);
        foreach (var name in new[] { "systemd", "Linux kernel", "bash", "sway", "pipewire", "gnome-shell", "sshd", "mariadbd" })
        {
            Assert.True(groups[name].Protected, name);
            var (asked, failed) = ProcessInsight.End(groups[name]);
            Assert.Equal((0, groups[name].Count), (asked, failed));
        }
        Assert.Empty(_signalled);
        Assert.False(groups["gimp"].Protected);
        Assert.Equal((1, 0), ProcessInsight.End(groups["gimp"]));
        Assert.Equal(new[] { 800 }, _signalled);
    }

    [Fact]
    public void HelpersOfTheProgramAndPartsOfPlasmaAreNotOfferedForEnding()
    {
        var before = ProcessInsight.OwnFolder;
        try
        {
            ProcessInsight.OwnFolder = "/home/u/.local/share/quicksweep/app/";
            _f.Proc(20, "quicksweep", exe: "/home/u/.local/share/quicksweep/app/quicksweep");
            _f.Proc(21, "helper", exe: "/home/u/.local/share/quicksweep/app/modules/sample/helper");
            _f.Proc(22, "helper", exe: "/home/u/Downloads/helper");
            _f.Proc(23, "ksecretd", exe: "/usr/bin/ksecretd");
            _f.Proc(24, "org_kde_powerde", exe: "/usr/libexec/org_kde_powerdevil");
            var groups = ProcessInsight.Group(_f.Procs()).ToDictionary(g => g.Name);
            Assert.Equal(2, groups["Quick Sweep"].Count);
            Assert.True(groups["Quick Sweep"].Protected);
            Assert.True(groups["ksecretd"].Protected);
            Assert.True(groups["org_kde_powerdevil"].Protected);
            Assert.False(groups["helper"].Protected);
        }
        finally { ProcessInsight.OwnFolder = before; }
    }

    /// <summary>As seen in WSL: process 2 is the distribution's init, and what it starts are ordinary programs.</summary>
    [Fact]
    public void ChildrenOfPid2AreNotKernelThreadsByThemselves()
    {
        _f.Proc(2, "init-systemd(Fe", parent: 1, args: new[] { "/init" }, uid: 0);
        _f.Proc(90, "gimp", parent: 2, exe: "/usr/bin/gimp", rssKb: 9000);
        var groups = ProcessInsight.Group(_f.Procs());
        Assert.Contains(groups, g => g.Name == "gimp" && !g.Protected);
        Assert.DoesNotContain(groups, g => g.Name == "Linux kernel");
    }

    [Fact]
    public void AReusedPidIsNotSignalled()
    {
        _f.Proc(800, "gimp", exe: "/usr/bin/gimp", start: 5000);
        _f.Proc(801, "gimp", exe: "/usr/bin/gimp", start: 5001);
        var group = Assert.Single(ProcessInsight.Group(_f.Procs()));
        _f.Proc(800, "bash", exe: "/usr/bin/bash", start: 9999);       // the number went to another program meanwhile
        _f.Delete("/proc/801");                                        // and this one has ended
        Assert.Equal((0, 0), ProcessInsight.End(group));
        Assert.Empty(_signalled);
    }

    [Fact]
    public void ProgramNames()
    {
        _f.Proc(1, "python3", exe: "/usr/bin/python3.14", args: new[] { "/usr/bin/python3", "/usr/bin/lutris" });
        _f.Proc(2, "python3", exe: "/usr/bin/python3.14", args: new[] { "python3", "-m", "http.server" });
        _f.Proc(3, "wine64-preloader", exe: "/usr/lib64/wine/wine64-preloader", args: new[] { "Z:\\home\\ann\\Games\\Old\\game.exe" });
        _f.Proc(4, "chrome", exe: "/opt/google/chrome/chrome (deleted)", args: new[] { "/opt/google/chrome/chrome --type=renderer" });
        _f.Proc(5, "nginx", uid: 33, args: new[] { "nginx: worker process" });
        _f.Proc(6, "electron", exe: "/usr/lib/electron30/electron", args: new[] { "electron", "/usr/lib/obsidian/app.asar" });
        _f.Proc(7, "bash", exe: "/usr/bin/bash", args: new[] { "bash", "-lc", "bash /opt/x/deps.sh 2>/dev/null | head -20" });
        _f.Proc(8, "sh", exe: "/usr/bin/bash", args: new[] { "/bin/sh", "--noprofile", "/home/ann/bin/sync.sh", "-c" });
        var programs = _f.Procs().OrderBy(p => p.Pid).Select(p => ProcDetails.Of(p).Program).ToList();
        Assert.Equal(new[] { "lutris", "python3.14", "game.exe", "chrome", "nginx", "obsidian", "bash", "sync" }, programs);
    }

    [Fact]
    public void AProcessThatChangedItsProgramIsReadAgain()
    {
        _f.Proc(40, "sh", exe: "/usr/bin/bash", start: 77);
        Assert.Equal("bash", ProcDetails.Of(_f.Procs().Single()).Program);
        _f.Proc(40, "gimp", exe: "/usr/bin/gimp", start: 77);          // exec keeps the pid and the start time
        Assert.Equal("gimp", ProcDetails.Of(_f.Procs().Single()).Program);
    }
}
