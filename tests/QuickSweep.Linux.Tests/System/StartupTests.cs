using QuickSweep.Core;
using Xunit;

namespace QuickSweep.Linux.Tests.SystemParts;

/// <summary>Desktop entries as in the freedesktop.org Desktop Entry and Autostart specifications; systemctl output as systemd prints it.</summary>
[Collection("system")]
public class StartupTests : IDisposable
{
    readonly Fixture _f = new();
    readonly Func<StartupManager.DisabledServices> _load = StartupManager.LoadDisabled;
    readonly Action<StartupManager.DisabledServices> _save = StartupManager.SaveDisabled;
    readonly StartupManager.DisabledServices _store = new();

    public StartupTests() { StartupManager.LoadDisabled = () => _store; StartupManager.SaveDisabled = _ => { }; }
    public void Dispose() { StartupManager.LoadDisabled = _load; StartupManager.SaveDisabled = _save; _f.Dispose(); }

    const string User = "/home/ann/.config/autostart/";
    const string System = "/etc/xdg/autostart/";

    static string Entry(string name, string exec, string extra = "") => $"[Desktop Entry]\nType=Application\nName={name}\nExec={exec}\n{extra}";

    List<StartupEntry> Load() => StartupManager.Load(_f.Procs());

    [Fact]
    public void WhatStartsOnThisDesktop()
    {
        _f.Env["XDG_CURRENT_DESKTOP"] = "ubuntu:GNOME";
        _f.Env["LANG"] = "el_GR.UTF-8";
        _f.File("/usr/bin/nextcloud", "");
        _f.File(User + "nextcloud.desktop", Entry("Nextcloud", "nextcloud --background %U", "TryExec=nextcloud\nName[el]=Νεξτκλάουντ\n"));
        _f.File(User + "gone.desktop", Entry("Uninstalled", "/opt/gone/app", "TryExec=/opt/gone/app\n"));
        _f.File(User + "kde-only.desktop", Entry("KDE thing", "kthing", "OnlyShowIn=KDE;\n"));
        _f.File(User + "not-gnome.desktop", Entry("Not on GNOME", "x", "NotShowIn=GNOME;Unity;\n"));
        _f.File(User + "gnome.desktop", Entry("GNOME thing", "gthing", "OnlyShowIn=GNOME;\n"));
        _f.File(User + "off.desktop", Entry("Switched off", "offapp", "X-GNOME-Autostart-enabled=false\n"));
        _f.File(User + "hidden.desktop", Entry("Hidden one", "hiddenapp", "Hidden=true\n"));
        _f.File(User + "deleted.desktop", "[Desktop Entry]\nHidden=true\n");
        _f.File(User + "link.desktop", "[Desktop Entry]\nType=Link\nName=A link\nURL=https://example.org\n");
        _f.File(User + "readme.txt", "not an entry");
        _f.File(System + "printer.desktop", Entry("Printer applet", "printer-applet"));
        _f.File(System + "removed.desktop", Entry("Removed by the system", "x", "Hidden=true\n"));
        _f.File(System + "org.gnome.SettingsDaemon.Color.desktop", Entry("Color", "/usr/libexec/gsd-color", "NoDisplay=true\nX-GNOME-Autostart-Phase=Initialization\n"));
        _f.File(System + "polkit-gnome-authentication-agent-1.desktop", Entry("Password prompts", "/usr/libexec/polkit-agent"));

        var list = Load().ToDictionary(e => e.Id);
        Assert.Equal(new[] { "gnome.desktop", "hidden.desktop", "nextcloud.desktop", "off.desktop", "org.gnome.SettingsDaemon.Color.desktop", "polkit-gnome-authentication-agent-1.desktop", "printer.desktop" },
            list.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal("Νεξτκλάουντ", list["nextcloud.desktop"].Name);
        Assert.Equal("/usr/bin/nextcloud", list["nextcloud.desktop"].ExePath);
        Assert.True(list["nextcloud.desktop"].Enabled);
        Assert.False(list["off.desktop"].Enabled);
        Assert.False(list["hidden.desktop"].Enabled);
        Assert.Equal(StartupKind.SystemAutostart, list["printer.desktop"].Kind);
        Assert.True(list["printer.desktop"].CanChange);
        Assert.False(list["org.gnome.SettingsDaemon.Color.desktop"].CanChange);
        Assert.False(list["polkit-gnome-authentication-agent-1.desktop"].CanChange);
    }

    [Theory]
    [InlineData("[Desktop Entry]\nName=A\nExec=a\n")]
    [InlineData("[Desktop Entry]\nName=A\nExec=a")]                                      // no newline at the end
    [InlineData("[Desktop Entry]\r\nName=A\r\nExec=a\r\n")]
    [InlineData("# mine\n[Desktop Entry]\nName=A\nExec=a\nHidden=false\n\n[Desktop Action x]\nName=X\nExec=a x\n")]
    [InlineData("[Desktop Entry]\nName=A\nExec=a\nX-GNOME-Autostart-enabled=true\n")]
    public void OwnEntryOffAndOnAgainIsTheSameFile(string original)
    {
        _f.File(User + "a.desktop", original);
        var e = Assert.Single(Load());
        Assert.True(e.Enabled);
        Assert.True(StartupManager.SetEnabled(e, false));
        Assert.False(Assert.Single(Load()).Enabled);
        Assert.NotEqual(original, _f.Read(User + "a.desktop"));
        Assert.True(StartupManager.SetEnabled(e, true));
        Assert.Equal(original, _f.Read(User + "a.desktop"));
        Assert.True(Assert.Single(Load()).Enabled);
    }

    [Theory]
    [InlineData("Hidden=true\n")]
    [InlineData("X-GNOME-Autostart-enabled=false\n")]
    [InlineData("Hidden=true\nX-GNOME-Autostart-enabled=false\n")]
    public void EntrySwitchedOffBySomeoneElseOnAndOffAgain(string off)
    {
        var original = Entry("A", "a", off);
        _f.File(User + "a.desktop", original);
        var e = Assert.Single(Load());
        Assert.False(e.Enabled);
        Assert.True(StartupManager.SetEnabled(e, true));
        Assert.True(Assert.Single(Load()).Enabled);
        Assert.True(StartupManager.SetEnabled(e, false));
        Assert.Equal(original, _f.Read(User + "a.desktop"));
    }

    [Fact]
    public void SystemEntryIsSwitchedOffByACopyAndTheCopyGoesAway()
    {
        var original = Entry("Printer applet", "printer-applet");
        _f.File(System + "printer.desktop", original);
        var e = Assert.Single(Load());

        Assert.True(StartupManager.SetEnabled(e, false));
        Assert.Equal(original, _f.Read(System + "printer.desktop"));
        Assert.Contains("\nHidden=true\n", _f.Read(User + "printer.desktop"));
        var off = Assert.Single(Load());
        Assert.False(off.Enabled);
        Assert.Equal(StartupKind.SystemAutostart, off.Kind);

        Assert.True(StartupManager.SetEnabled(off, true));
        Assert.False(_f.Exists(User + "printer.desktop"));
        Assert.True(Assert.Single(Load()).Enabled);
    }

    [Fact]
    public void SystemEntryThatIsOffByDefaultCanBeSwitchedOnAndBack()
    {
        _f.File(System + "a.desktop", Entry("A", "a", "X-GNOME-Autostart-enabled=false\n"));
        var e = Assert.Single(Load());
        Assert.False(e.Enabled);
        Assert.True(StartupManager.SetEnabled(e, true));
        Assert.True(_f.Exists(User + "a.desktop"));
        Assert.True(Assert.Single(Load()).Enabled);
        Assert.True(StartupManager.SetEnabled(e, false));
        Assert.False(_f.Exists(User + "a.desktop"));
    }

    [Fact]
    public void ACopyTheUserEditedIsKept()
    {
        _f.File(System + "a.desktop", Entry("A", "a"));
        var e = Assert.Single(Load());
        StartupManager.SetEnabled(e, false);
        _f.File(User + "a.desktop", _f.Read(User + "a.desktop").Replace("Exec=a", "Exec=a --quiet"));
        Assert.True(StartupManager.SetEnabled(e, true));
        Assert.Contains("Exec=a --quiet", _f.Read(User + "a.desktop"));
        Assert.True(Assert.Single(Load()).Enabled);
    }

    [Fact]
    public void AnEmptyUserFileHidesTheSystemEntry()
    {
        _f.File(System + "a.desktop", Entry("A", "a"));
        _f.File(User + "a.desktop", "");
        var e = Assert.Single(Load());
        Assert.False(e.Enabled);
        Assert.False(e.CanChange);
        Assert.False(StartupManager.SetEnabled(e, true));
        Assert.Equal("", _f.Read(User + "a.desktop"));
    }

    [Fact]
    public void RunningMemoryIsCountedOnce()
    {
        _f.File(User + "syncthing.desktop", Entry("Syncthing", "/usr/bin/syncthing serve --no-browser"));
        _f.File(User + "discord.desktop", Entry("Discord", "flatpak run --branch=stable com.discordapp.Discord --start-minimized"));
        _f.File(User + "applet.desktop", Entry("Applet", "applet"));
        _f.Proc(10, "syncthing", exe: "/usr/bin/syncthing", rssKb: 100_000);
        _f.Proc(11, "syncthing", parent: 10, exe: "/usr/bin/syncthing", rssKb: 50_000);
        _f.Proc(20, "Discord", exe: "/app/discord/Discord", rssKb: 300_000, cgroup: "/user.slice/app.slice/app-flatpak-com.discordapp.Discord-20.scope");
        _f.Proc(30, "applet", exe: "/usr/libexec/applet-real", rssKb: 7_000, cgroup: "/user.slice/app.slice/app-applet@autostart.service");
        _f.Proc(40, "syncthing", uid: 33, args: new[] { "/usr/bin/syncthing" }, rssKb: 999_999);       // somebody else's

        var list = Load().ToDictionary(e => e.Id);
        Assert.Equal((150_000L * 1024, 2), (list["syncthing.desktop"].RamBytes, list["syncthing.desktop"].ProcessCount));
        Assert.Equal(300_000L * 1024, list["discord.desktop"].RamBytes);
        Assert.Equal(7_000L * 1024, list["applet.desktop"].RamBytes);
        Assert.Equal("discord.desktop", Load()[0].Id);                  // biggest first
    }

    [Fact]
    public void UserServicesOffAndOnAgain()
    {
        var state = new Dictionary<string, string>
        {
            ["syncthing.service"] = "enabled", ["pipewire.service"] = "enabled", ["grub-boot-success.service"] = "static",
            ["distro-wide.service"] = "enabled", ["app@.service"] = "enabled", ["unused.service"] = "disabled"
        };
        var calls = new List<string>();
        _f.Systemctl = args =>
        {
            calls.Add(string.Join(' ', args));
            if (args.Contains("list-unit-files")) return (0, string.Concat(state.Select(s => $"{s.Key,-40} {s.Value,-10} enabled\n")));
            if (args.Contains("show"))
                return (0, string.Join("\n", args.Where(a => a.EndsWith(".service")).Select(u =>
                    $"ExecStart={{ path=/usr/bin/{u[..^8]} ; argv[]=/usr/bin/{u[..^8]} --flag ; ignore_errors=no ; start_time=[n/a] }}\nId={u}\nDescription={(u == "syncthing.service" ? "Syncthing - file synchronization" : u)}\n")));
            state[args[^1]] = args[1] == "enable" ? "enabled" : "disabled";
            return (0, "");
        };
        _f.Use();
        _f.Link("/home/ann/.config/systemd/user/default.target.wants/syncthing.service", "/usr/lib/systemd/user/syncthing.service");
        _f.Proc(50, "syncthing", exe: "/usr/bin/syncthing", rssKb: 40_000, cgroup: "/user.slice/user-1000.slice/user@1000.service/app.slice/syncthing.service");

        var list = Load().ToDictionary(e => e.Id);
        Assert.Equal(new[] { "distro-wide.service", "pipewire.service", "syncthing.service" }, list.Keys.OrderBy(k => k, StringComparer.Ordinal));
        var st = list["syncthing.service"];
        Assert.Equal(("Syncthing - file synchronization", "/usr/bin/syncthing --flag", "/usr/bin/syncthing", true, true, 40_000L * 1024),
            (st.Name, st.Command, st.ExePath, st.Enabled, st.CanChange, st.RamBytes));
        Assert.False(list["pipewire.service"].CanChange);
        Assert.False(list["distro-wide.service"].CanChange);          // enabled for everyone: a user cannot switch that off and back
        Assert.False(StartupManager.SetEnabled(list["pipewire.service"], false));

        Assert.True(StartupManager.SetEnabled(st, false));
        Assert.Contains("--user disable syncthing.service", calls);
        _f.Delete("/home/ann/.config/systemd/user/default.target.wants/syncthing.service");      // what disable does
        var off = Load().Single(e => e.Id == "syncthing.service");                              // still listed
        Assert.False(off.Enabled);
        Assert.True(off.CanChange);
        Assert.True(StartupManager.SetEnabled(off, true));
        Assert.Contains("--user enable syncthing.service", calls);
        Assert.Empty(_store.Units);
    }

    [Fact]
    public void WithoutSystemdOnlyTheFilesAreListed()
    {
        _f.File(User + "a.desktop", Entry("A", "a"));
        Assert.Single(Load());
    }

    [Theory]
    [InlineData("firefox %u", "firefox")]
    [InlineData("env BAMF_DESKTOP_FILE_HINT=/x.desktop /snap/bin/slack %U", "/snap/bin/slack")]
    [InlineData("GDK_BACKEND=x11 \"/opt/My App/run\" --x", "/opt/My App/run")]
    [InlineData("env -u WAYLAND_DISPLAY steam -silent", "steam")]
    public void ProgramOfAnExecLine(string exec, string program)
        => Assert.Equal(program, DesktopFile.Program(DesktopFile.ExecArgs(exec)));
}
