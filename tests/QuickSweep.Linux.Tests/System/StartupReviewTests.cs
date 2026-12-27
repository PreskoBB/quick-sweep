using System.Text;
using QuickSweep.Core;
using QuickSweep.Linux.Tests.Clean;
using Xunit;

namespace QuickSweep.Linux.Tests.SystemParts;

/// <summary>What an independent review tried against the Startup page and End.</summary>
[Collection("system")]
public class StartupReviewTests : IDisposable
{
    readonly Fixture _f = new();
    readonly Func<StartupManager.DisabledServices> _load = StartupManager.LoadDisabled;
    readonly Action<StartupManager.DisabledServices> _save = StartupManager.SaveDisabled;
    readonly Func<int, bool> _terminate = ProcessInsight.Terminate;
    readonly List<int> _signalled = new();

    public StartupReviewTests()
    {
        var store = new StartupManager.DisabledServices();
        StartupManager.LoadDisabled = () => store; StartupManager.SaveDisabled = _ => { };
        ProcessInsight.Terminate = pid => { _signalled.Add(pid); return true; };
    }

    public void Dispose() { StartupManager.LoadDisabled = _load; StartupManager.SaveDisabled = _save; ProcessInsight.Terminate = _terminate; _f.Dispose(); }

    const string User = "/home/ann/.config/autostart/";
    const string System = "/etc/xdg/autostart/";

    static string Entry(string name, string exec, string extra = "") => $"[Desktop Entry]\nType=Application\nName={name}\nExec={exec}\n{extra}";

    List<StartupEntry> Load() => StartupManager.Load(_f.Procs());

    /// <summary>"ln -s ~/.local/share/applications/app.desktop ~/.config/autostart/" is in many guides.</summary>
    [LinuxTheory]
    [InlineData("/home/ann/.local/share/applications/app.desktop", true)]
    [InlineData("/usr/share/applications/app.desktop", false)]
    public void ALinkToTheApplicationItselfNeverHidesTheApplication(string application, bool writable)
    {
        // "Hidden=true" in the application's own file means "deleted": it would vanish from the menu
        var original = Entry("App", "app");
        _f.File(application, original);
        Directory.CreateDirectory(_f.Real(User));
        var link = _f.Real(User + "app.desktop");
        File.CreateSymbolicLink(link, _f.Real(application));
        if (!writable) File.SetUnixFileMode(Path.GetDirectoryName(_f.Real(application))!, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var e = Assert.Single(Load());
            Assert.True(StartupManager.SetEnabled(e, false));
            Assert.Equal(original, _f.Read(application));
            Assert.False(Assert.Single(Load()).Enabled);

            Assert.True(StartupManager.SetEnabled(e, true));
            Assert.Equal(original, _f.Read(application));
            Assert.Equal(_f.Real(application), new FileInfo(link).LinkTarget);        // the start again: the link itself
            Assert.True(Assert.Single(Load()).Enabled);
        }
        finally { File.SetUnixFileMode(Path.GetDirectoryName(_f.Real(application))!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    /// <summary>Dotfile managers link the entry to a file of the same meaning: that one is changed, as before.</summary>
    [LinuxFact]
    public void ALinkIntoDotfilesIsStillFollowed()
    {
        var original = Entry("App", "app");
        _f.File("/home/ann/dotfiles/autostart/app.desktop", original);
        Directory.CreateDirectory(_f.Real(User));
        File.CreateSymbolicLink(_f.Real(User + "app.desktop"), _f.Real("/home/ann/dotfiles/autostart/app.desktop"));
        var e = Assert.Single(Load());
        Assert.True(StartupManager.SetEnabled(e, false));
        Assert.Contains("Hidden=true", _f.Read("/home/ann/dotfiles/autostart/app.desktop"));
        Assert.True(StartupManager.SetEnabled(e, true));
        Assert.Equal(original, _f.Read("/home/ann/dotfiles/autostart/app.desktop"));
    }

    [Fact]
    public void AFileThatIsNotUtf8ComesBackByteForByte()
    {
        // an old entry in Latin-1
        var original = Encoding.Latin1.GetBytes(Entry("Caf\u00e9", "cafe", "Comment=d\u00e9mon\n"));
        _f.File(User + "cafe.desktop", "");
        File.WriteAllBytes(_f.Real(User + "cafe.desktop"), original);
        var e = Assert.Single(Load());
        Assert.True(StartupManager.SetEnabled(e, false));
        Assert.False(Assert.Single(Load()).Enabled);
        Assert.True(StartupManager.SetEnabled(e, true));
        Assert.Equal(original, File.ReadAllBytes(_f.Real(User + "cafe.desktop")));
    }

    [Fact]
    public void AUserFileWithoutACommandCanNotBeSwitchedOnByLyingAboutIt()
    {
        // it replaces the system entry and starts nothing, whatever Hidden says
        _f.File(System + "a.desktop", Entry("A", "a"));
        _f.File(User + "a.desktop", "[Desktop Entry]\nHidden=true\n");
        var e = Assert.Single(Load());
        Assert.False(e.Enabled);
        Assert.False(e.CanChange);
        Assert.False(StartupManager.SetEnabled(e, true));
        Assert.Equal("[Desktop Entry]\nHidden=true\n", _f.Read(User + "a.desktop"));
    }

    /// <summary>The entries as Fedora ships them (the keys that matter).</summary>
    [Theory]
    [InlineData("LXQt", "lxqt-panel", "OnlyShowIn=LXQt;\nX-LXQt-Module=true\n")]
    [InlineData("LXQt", "lxqt-desktop", "OnlyShowIn=LXQt;\nX-LXQt-Module=true\n")]
    [InlineData("LXQt", "lxqt-policykit-agent", "OnlyShowIn=LXQt;\nX-LXQt-Module=true\n")]
    [InlineData("LXQt", "lxqt-globalkeyshortcuts", "OnlyShowIn=LXQt;\nX-LXQt-Module=true\n")]
    [InlineData("XFCE", "xfsettingsd", "OnlyShowIn=XFCE;\n")]
    [InlineData("XFCE", "xfce-polkit", "OnlyShowIn=XFCE;\n")]
    [InlineData("KDE", "imsettings-start", "")]
    public void PiecesOfTheDesktopCanNotBeSwitchedOff(string desktop, string id, string keys)
    {
        _f.Env["XDG_CURRENT_DESKTOP"] = desktop;
        _f.File(System + id + ".desktop", Entry(id, id, keys));
        _f.File(System + "blueman.desktop", Entry("Blueman", "blueman-applet"));
        var list = Load().ToDictionary(e => e.Id);
        Assert.False(list[id + ".desktop"].CanChange);
        Assert.False(StartupManager.SetEnabled(list[id + ".desktop"], false));
        Assert.False(_f.Exists(User + id + ".desktop"));
        Assert.True(list["blueman.desktop"].CanChange);
    }

    /// <summary>
    /// "systemctl disable" also removes the link that is the unit file itself ("including manually created symlinks"): after that there
    /// is nothing left to switch on.
    /// </summary>
    [LinuxFact]
    public void AServiceThatIsALinkToSomewhereElseIsNotSwitched()
    {
        _f.Systemctl = args => args.Contains("list-unit-files") ? (0, "mine.service enabled enabled\nplain.service enabled enabled\n") : (0, "");
        _f.Use();
        _f.File("/home/ann/dotfiles/mine.service", "[Service]\nExecStart=/bin/true\n");
        _f.File("/home/ann/.config/systemd/user/plain.service", "[Service]\nExecStart=/bin/true\n");
        File.CreateSymbolicLink(_f.Real("/home/ann/.config/systemd/user/mine.service"), _f.Real("/home/ann/dotfiles/mine.service"));
        foreach (var unit in new[] { "mine", "plain" }) _f.Link($"/home/ann/.config/systemd/user/default.target.wants/{unit}.service", $"/home/ann/.config/systemd/user/{unit}.service");
        var list = Load().ToDictionary(e => e.Id);
        Assert.True(list["plain.service"].CanChange);
        Assert.False(list["mine.service"].CanChange);
        Assert.False(StartupManager.SetEnabled(list["mine.service"], false));
    }

    // ---- End -------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("dwm")]
    [InlineData("xmonad-x86_64-linux")]
    [InlineData("herbstluftwm")]
    [InlineData("fluxbox")]
    [InlineData("icewm")]
    [InlineData("enlightenment")]
    [InlineData("gamescope-wl")]
    [InlineData("dde-session")]
    [InlineData("lxsession")]
    [InlineData("gala")]
    [InlineData("metacity")]
    public void OtherWindowManagersAreTheSessionToo(string program)
    {
        _f.Proc(900, program[..Math.Min(15, program.Length)], exe: "/usr/bin/" + program);
        var group = Assert.Single(ProcessInsight.Group(_f.Procs()), g => g.Procs.Any(p => p.Pid == 900));
        Assert.True(group.Protected);
        ProcessInsight.End(group);
        Assert.Empty(_signalled);
    }

    [Fact]
    public void WhateverTheLoginManagerStartedIsTheSession()
    {
        // a window manager nobody has heard of: the login manager (root) starts it as the user, in the session's own scope
        const string scope = "/user.slice/user-1000.slice/session-2.scope";
        _f.Proc(1, "systemd", parent: 0, args: new[] { "/usr/lib/systemd/systemd" }, uid: 0);
        _f.Proc(800, "lightdm", parent: 1, uid: 0, args: new[] { "lightdm --session-child 12 19" }, cgroup: scope);
        _f.Proc(801, "mywm", parent: 800, exe: "/home/ann/bin/mywm", cgroup: scope);
        _f.Proc(802, "gimp", parent: 801, exe: "/usr/bin/gimp", cgroup: scope);
        var groups = ProcessInsight.Group(_f.Procs()).ToDictionary(g => g.Name);
        Assert.True(groups["mywm"].Protected);
        Assert.False(groups["gimp"].Protected);
    }
}
