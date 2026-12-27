using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using QuickSweep.Native;

namespace QuickSweep.Core;

/// <summary>
/// Processes grouped into apps: a running game under the game's name, else by flatpak, snap or systemd app scope, else by the program.
/// The application's name comes from its .desktop file. All Firefox processes are one row.
/// </summary>
public static class ProcessInsight
{
    static readonly object L = new();
    static readonly HashSet<int> ProtectedPids = new();
    static readonly Dictionary<string, string> Icons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What runs from the program's own folder (a helper of a module) is Quick Sweep, not an app to end. Replaceable in tests.</summary>
    internal static string OwnFolder = AppContext.BaseDirectory;

    /// <summary>How a signal is sent (replaceable in tests).</summary>
    internal static Func<int, bool> Terminate = pid => kill(pid, 15) == 0;          // SIGTERM
    [DllImport("libc", SetLastError = true)] static extern int kill(int pid, int signal);

    /// <summary>The session itself: the compositor or window manager, the desktop shell, the service managers, the sound and message buses.</summary>
    static readonly Regex Session = new(
        @"^(systemd|\(sd-pam\)|dbus-daemon|dbus-broker(-launch)?|pipewire(-pulse)?|wireplumber|pulseaudio|gnome-shell|gnome-session(-binary)?|mutter|gnome-keyring-daemon|gsd-\S+|" +
        @"kwin_wayland(_wrapper)?|kwin_x11|plasmashell|plasma_session|ksmserver|kded\d|startplasma-\S+|kwalletd\d|ksecretd|org_kde_powerdevil|kactivitymanagerd|kglobalaccel\S*|xembedsniproxy|gmenudbusmenuproxy|plasma-keyboard|cinnamon(-session(-binary)?)?|muffin|xfce4-session|xfce4-panel|xfwm4|xfdesktop|xfsettingsd|" +
        @"mate-session|mate-panel|marco|lxqt-session|lxqt-panel|budgie-(wm|panel|daemon)|cosmic-(comp|session|panel)|sway|Hyprland|river|wayfire|labwc|niri|weston|openbox|i3|bspwm|awesome|qtile|" +
        @"dwm|xmonad\S*|herbstluftwm|fluxbox|icewm(-session)?|jwm|enlightenment(_start)?|spectrwm|leftwm\S*|i3-with-shmlog|hyprland|start-hyprland|cage|gamescope\S*|phoc|phosh\S*|compiz|gala|wingpanel|" +
        @"metacity|gnome-flashback|unity\S*|lxsession|lxpanel|startdde|dde-(session\S*|shell|dock|desktop|launcher)|deepin-(wm|kwin|metacity)\S*|ukui-(session|panel|kwin)\S*|fvwm\S*|wmaker|twm|cwm|e16|ratpoison|sawfish|stumpwm|xinit|startx|" +
        @"Xorg|X|Xwayland|gdm\S*|sddm(-helper)?|lightdm|greetd|login|sshd|seatd|uwsm|gvfsd\S*|xdg-desktop-portal\S*|xdg-document-portal|xdg-permission-store|at-spi\S*|ibus-\S+|fcitx5?|polkit\S*|quicksweep)$");

    static readonly HashSet<string> SnapAndServiceLaunchers = new(StringComparer.OrdinalIgnoreCase) { "gnome", "flatpak", "kde", "dbus", "cosmic", "xfce", "sway", "hyprland", "niri", "uwsm", "lxqt", "mate", "cinnamon" };

    public static List<AppGroup> Group(List<ProcInfo> procs)
    {
        lock (L)
        {
            ProtectedPids.Clear();
            var games = new Dictionary<int, Games.Running>();
            foreach (var g in Games.Find(procs, null))
                foreach (var pid in g.Pids) games.TryAdd(pid, g);

            var byPid = new Dictionary<int, ProcInfo>(procs.Count);
            foreach (var p in procs) byPid[p.Pid] = p;
            Protect(Environment.ProcessId, byPid);

            var map = new Dictionary<string, AppGroup>(StringComparer.OrdinalIgnoreCase);
            var mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in procs)
            {
                var d = ProcDetails.Of(p);
                string name; string? path = null; DesktopFile? entry = null; bool system = false;
                if (d.Kernel) { name = "Linux kernel"; system = true; }
                else
                {
                    path = d.Exe;
                    var program = d.Program;
                    bool own = path != null && path.StartsWith(OwnFolder, StringComparison.Ordinal);
                    // the Wine server and the other helpers of a game are part of what the game uses
                    if (games.TryGetValue(p.Pid, out var game)) name = game.Name;
                    else if (own) (name, entry) = ("Quick Sweep", DesktopApps.ByProgram("quicksweep"));
                    else (name, entry) = Identify(d, program);
                    if (p.Pid == 1 || own || Session.IsMatch(program) || Session.IsMatch(p.Name) || StartedByLogin(p, d, byPid)) Protect(p.Pid, byPid);
                }

                string key = "app:" + name.ToLowerInvariant();
                if (!map.TryGetValue(key, out var g)) map[key] = g = new AppGroup { Key = key, Name = name, ExePath = path };
                g.PrivateBytes += p.PrivateWs;
                g.Commit += p.Commit;
                g.Count++;
                g.Procs.Add(p);
                g.ExePath ??= path;
                if (system) g.Protected = true;
                if (d.Uid == Host.Uid) mine.Add(key);
                if (entry?.Get("Icon") is { } icon) Icons[key] = icon;
            }
            foreach (var g in map.Values)
                if (!mine.Contains(g.Key) || g.Procs.Any(p => ProtectedPids.Contains(p.Pid))) g.Protected = true;
            return map.Values.OrderByDescending(g => g.PrivateBytes).ToList();
        }
    }

    /// <summary>
    /// What the login manager (another user's process) started in the scope of the login session: the session itself, also when it is a
    /// window manager that is not in the list above.
    /// </summary>
    static bool StartedByLogin(ProcInfo p, ProcDetails d, Dictionary<int, ProcInfo> byPid)
        => d.Uid == Host.Uid && p.ParentPid > 1 && byPid.TryGetValue(p.ParentPid, out var by) && ProcDetails.Of(by).Uid != Host.Uid && d.Cgroup.Contains("/session-");

    /// <summary>A process of the session, and everything it was started by, is never offered for closing.</summary>
    static void Protect(int pid, Dictionary<int, ProcInfo> byPid)
    {
        for (int depth = 0; depth < 40 && pid > 0 && ProtectedPids.Add(pid); depth++)
            pid = byPid.TryGetValue(pid, out var p) ? p.ParentPid : 0;
    }

    static (string name, DesktopFile? entry) Identify(ProcDetails d, string program)
    {
        var own = DesktopApps.ByProgram(program);
        if (AppId(d.Cgroup) is var (id, packaged) && id != null)
        {
            var app = DesktopApps.ById(id) ?? DesktopApps.ById(id + "_" + id);                  // snap: firefox_firefox.desktop
            if (app != null)
            {
                // what runs inside a terminal is its own program, not "the terminal"
                if (!app.List("Categories").Contains("TerminalEmulator") || own == app) return (app.Name, app);
            }
            else if (packaged) return (Pretty(id), own);
        }
        if (own != null) return (own.Name, own);
        return (program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? program[..^4] : program, null);
    }

    static string Pretty(string id)
    {
        var last = id.Split('.')[^1];
        return last.Length == 0 ? id : char.ToUpperInvariant(last[0]) + last[1..];
    }

    /// <summary>
    /// The application a cgroup belongs to: "app[-launcher]-ID-RANDOM.scope", "app[-launcher]-ID[@RANDOM].service" (systemd's rules for
    /// desktops), "snap.NAME.APP-UUID.scope". <c>packaged</c>: flatpak or snap, where the id is the application even without a .desktop file.
    /// </summary>
    internal static (string? id, bool packaged) AppId(string cgroup)
    {
        var parts = cgroup.Split('/');
        for (int i = parts.Length - 1; i >= 0; i--)
        {
            var unit = parts[i];
            if (unit.StartsWith("snap.") && unit.Split('.') is { Length: >= 3 } snap) return (snap[1], true);
            if (!unit.StartsWith("app-")) continue;
            var scope = unit.EndsWith(".scope");
            var service = unit.EndsWith(".service");
            var slice = unit.EndsWith(".slice");
            if (!scope && !service && !slice) continue;
            var body = unit[4..unit.LastIndexOf('.')];
            var at = body.IndexOf('@');
            if (at >= 0) body = body[..at];
            var fields = body.Split('-').ToList();
            if (scope && fields.Count > 1) fields.RemoveAt(fields.Count - 1);                    // the random part
            bool flatpak = fields.Count > 1 && fields[0] == "flatpak";
            if (fields.Count > 1 && SnapAndServiceLaunchers.Contains(fields[0])) fields.RemoveAt(0);
            var id = Unescape(string.Join('-', fields));
            if (id.Length > 0) return (id, flatpak);
        }
        return (null, false);
    }

    /// <summary>systemd writes "-" and other characters in unit names as \x2d.</summary>
    static string Unescape(string s) => s.IndexOf('\\') < 0 ? s : Regex.Replace(s, @"\\x([0-9a-fA-F]{2})", m => ((char)Convert.ToByte(m.Groups[1].Value, 16)).ToString());

    /// <summary>The icon name (or path) of the app's .desktop file, for the pages.</summary>
    public static string? IconName(AppGroup g) { lock (L) return Icons.TryGetValue(g.Key, out var i) ? i : null; }

    public static void Prune(List<ProcInfo> live) => ProcDetails.Prune(live);

    /// <summary>Asks an app to close (SIGTERM). Only processes of this user, never the session's own (Protected).</summary>
    public static (int asked, int failed) End(AppGroup g)
    {
        if (g.Protected) return (0, g.Count);
        int asked = 0, failed = 0;
        foreach (var p in g.Procs)
        {
            bool session;
            lock (L) session = ProtectedPids.Contains(p.Pid);
            if (session || p.Pid <= 1 || p.Pid == Environment.ProcessId || ProcDetails.Of(p).Uid != Host.Uid) { failed++; continue; }
            var start = ProcessTable.StartTime(p.Pid);
            if (start < 0) continue;                              // already gone
            if (start != p.CreateTime) continue;                  // the number now belongs to another program
            if (Terminate(p.Pid)) asked++; else failed++;
        }
        Log.Write($"end task '{g.Name}': asked {asked} to close, {failed} failed");
        return (asked, failed);
    }
}
