using System.Text;
using QuickSweep.Native;

namespace QuickSweep.Core;

public enum StartupKind { UserAutostart, SystemAutostart, UserService }

public sealed class StartupEntry
{
    public string Name = "", Command = "", Source = "", Id = "", Publisher = "";
    public string? ExePath;
    public StartupKind Kind;
    public bool Enabled, CanChange = true;
    public long RamBytes;
    public int ProcessCount;
    /// <summary>The icon of the .desktop file, when it names one.</summary>
    public string? Icon;
}

/// <summary>
/// ~/.config/autostart, /etc/xdg/autostart (switched off by a copy with Hidden=true in ~/.config/autostart, the documented way) and the
/// enabled systemd user services. Nothing of anyone else is ever deleted; toggling twice returns to the start, byte for byte.
/// </summary>
public static class StartupManager
{
    const string Marker = "X-QuickSweep-Was-";                 // what a key held before it was switched
    const string CopyMarker = "X-QuickSweep-Copy=";             // our own copy of a system entry, with its checksum
    const string LinkMarker = "X-QuickSweep-Link=";             // our copy stands where a link to this file was
    const string DisabledStore = "startup-disabled.json";

    /// <summary>Services the desktop itself needs: listed, but not for switching off.</summary>
    static readonly string[] Essential = { "dbus", "pipewire", "wireplumber", "pulseaudio", "xdg-", "gvfs", "at-spi", "gnome-", "org.gnome.", "plasma-", "cosmic-", "systemd-" };

    static readonly string[] DesktopPieces = { "polkit", "at-spi", "gnome-keyring", "pipewire", "pulseaudio", "xdg-", "im-launch", "imsettings", "xfsettingsd", "xfce-polkit" };

    public sealed class DisabledServices { public List<string> Units { get; set; } = new(); }
    /// <summary>Where the services switched off here are remembered (replaceable in tests).</summary>
    internal static Func<DisabledServices> LoadDisabled = () => JsonStore.Load<DisabledServices>(DisabledStore);
    internal static Action<DisabledServices> SaveDisabled = s => JsonStore.Save(DisabledStore, s);

    public static List<StartupEntry> Load(List<ProcInfo> procs)
    {
        if (Demo.On) return Demo.Startup();
        var list = new List<StartupEntry>();
        Autostart(list);
        Services(list);
        MeasureRam(list, procs);
        return list.OrderByDescending(e => e.RamBytes).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool SetEnabled(StartupEntry e, bool enabled)
    {
        if (!e.CanChange) return false;
        try
        {
            bool ok = e.Kind == StartupKind.UserService ? SetService(e.Id, enabled) : SetAutostart(e, enabled);
            if (ok) e.Enabled = enabled;
            Log.Write($"startup '{e.Name}' ({e.Source}) -> {(enabled ? "enabled" : "disabled")}{(ok ? "" : " FAILED")}");
            return ok;
        }
        catch (Exception ex) { Log.Write("startup toggle failed: " + ex.Message); return false; }
    }

    // ---- autostart files ------------------------------------------------------------------------------------------------

    static string UserDir => DesktopFile.ConfigHome + "/autostart";
    static IEnumerable<string> SystemDirs => DesktopFile.ConfigDirs.Select(d => d.TrimEnd('/') + "/autostart");

    static void Autostart(List<StartupEntry> list)
    {
        var system = new Dictionary<string, string>(StringComparer.Ordinal);          // file name -> path, the first folder wins
        foreach (var dir in SystemDirs)
            foreach (var f in Host.Files(dir))
                if (f.EndsWith(".desktop")) system.TryAdd(f, dir + "/" + f);
        var user = Host.Files(UserDir).Where(f => f.EndsWith(".desktop")).ToHashSet(StringComparer.Ordinal);
        var desktops = (Host.Env("XDG_CURRENT_DESKTOP") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries);

        foreach (var file in user.Union(system.Keys))
        {
            var mine = user.Contains(file) ? DesktopFile.Read(UserDir + "/" + file) : null;
            var theirs = system.TryGetValue(file, out var path) ? DesktopFile.Read(path) : null;
            // a system entry that is Hidden in the system folder does not exist
            if (theirs?.Is("Hidden", true) == true) theirs = null;
            var effective = mine ?? theirs;
            if (effective == null) continue;
            // a user file that is no entry (empty, a link to /dev/null) or names no program still hides the system one, whatever it says
            bool blanked = user.Contains(file) && (mine == null || theirs != null && string.IsNullOrWhiteSpace(mine.Get("Exec")));
            // a user file that only says Hidden=true hides the system one: the rest comes from there
            var shown = effective.Get("Exec") != null || theirs == null ? effective : theirs;
            if (shown.Get("Type") is { } type && type != "Application") continue;
            var exec = shown.Get("Exec");
            if (string.IsNullOrWhiteSpace(exec)) continue;
            if (desktops.Length > 0)
            {
                var only = shown.List("OnlyShowIn").ToList();
                if (only.Count > 0 && !only.Intersect(desktops).Any()) continue;
                if (shown.List("NotShowIn").Intersect(desktops).Any()) continue;
            }
            if (shown.Get("TryExec") is { Length: > 0 } needs && DesktopFile.FindProgram(needs) == null) continue;

            var program = DesktopFile.Program(DesktopFile.ExecArgs(exec));
            var kind = theirs != null ? StartupKind.SystemAutostart : StartupKind.UserAutostart;
            // the desktop's own pieces (keyring, password prompts, settings daemons): switching them off breaks the session
            bool part = theirs != null && (theirs.Is("NoDisplay", true) || theirs.Get("X-GNOME-Autostart-Phase") != null || theirs.Get("X-KDE-autostart-phase") != null || theirs.Is("X-LXQt-Module", true)
                || DesktopPieces.Any(x => file.StartsWith(x, StringComparison.OrdinalIgnoreCase)));
            list.Add(new StartupEntry
            {
                Name = shown.Name, Command = exec, Kind = kind, Id = file, Icon = shown.Get("Icon"), CanChange = !part && !blanked,
                ExePath = DesktopFile.FindProgram(program) ?? (program.Length > 0 ? program : null),
                Source = blanked ? "Switched off by a file in your autostart folder" : part ? "Part of the desktop" : kind == StartupKind.SystemAutostart ? "For all users (system autostart)" : "Your autostart folder",
                Enabled = !blanked && !effective.Is("Hidden", true) && !effective.Is("X-GNOME-Autostart-enabled", false)
            });
        }
    }

    static bool SetAutostart(StartupEntry e, bool enabled)
    {
        if (e.Id.Contains('/') || !e.Id.EndsWith(".desktop")) return false;
        var target = UserDir + "/" + e.Id;
        var system = SystemDirs.Select(d => d + "/" + e.Id).FirstOrDefault(Host.Exists);
        var current = Host.Exists(target) ? Read(target) : null;
        if (current == null && Host.Exists(target)) return false;                        // there but unreadable: never write over it
        var original = system == null ? null : Read(system);

        if (current == null)
        {
            if (original == null) return false;
            var copy = Switch(original, enabled);
            if (copy != original) Write(target, Stamp(copy));                            // else the system entry says so already
            return true;
        }

        // a link to the application's own entry: "Hidden" in there means deleted, and the application would vanish from the menu.
        // A copy takes the place of the link, and the link comes back when it is switched the other way
        var place = new FileInfo(Host.Real(target));
        if (place.LinkTarget is { } link && place.ResolveLinkTarget(true) is { } application && application.FullName.Contains("/applications/"))
        {
            if (link.Contains('\n')) return false;
            Put(place.FullName, Stamp(Insert(Switch(current, enabled), LinkMarker + Raw(link))));
            return true;
        }
        if (current.Split('\n').FirstOrDefault(l => l.StartsWith(LinkMarker)) is { } was && IsUnchangedCopy(current))
        {
            var again = place.FullName + ".quicksweep-new";
            File.Delete(again);
            File.CreateSymbolicLink(again, Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(was[LinkMarker.Length..])));
            if (File.Exists(again) && IsOn(Encoding.Latin1.GetString(File.ReadAllBytes(again))) == enabled) { File.Move(again, place.FullName, overwrite: true); return true; }
            File.Delete(again);                                                           // the application is gone or says something else now
        }

        // our own copy, unchanged since we wrote it, going back to what the system entry says: removing it is the way to exactly the start
        if (original != null && IsOn(original) == enabled && IsUnchangedCopy(current)) { File.Delete(Host.Real(target)); return true; }
        Write(target, Switch(current, enabled));
        return true;
    }

    static bool IsOn(string text) => DesktopFile.Parse(text) is { } f && !f.Is("Hidden", true) && !f.Is("X-GNOME-Autostart-enabled", false);

    /// <summary>The bytes of the file as they are, one character each: an entry in another encoding comes back unchanged.</summary>
    static string? Read(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(Host.Real(path));
            return bytes.Length > 1_000_000 ? null : Encoding.Latin1.GetString(bytes);
        }
        catch { return null; }
    }

    static string Raw(string text) => Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(text));

    static void Write(string path, string text)
    {
        var real = Host.Real(path);
        Directory.CreateDirectory(Path.GetDirectoryName(real)!);
        // a link (dotfile managers) is followed: its target gets the new text and the link stays
        var info = new FileInfo(real);
        Put(info.LinkTarget == null ? real : info.ResolveLinkTarget(true)!.FullName, text);
    }

    static void Put(string target, string text)
    {
        var tmp = target + ".quicksweep-new";
        File.WriteAllBytes(tmp, Encoding.Latin1.GetBytes(text));
        if (!OperatingSystem.IsWindows() && File.Exists(target)) File.SetUnixFileMode(tmp, File.GetUnixFileMode(target));
        File.Move(tmp, target, overwrite: true);
    }

    static string Stamp(string text)
    {
        var body = string.Join('\n', text.Split('\n').Where(l => !l.StartsWith(CopyMarker)));
        return Insert(body, CopyMarker + Sum(body));
    }

    static bool IsUnchangedCopy(string text)
    {
        var lines = text.Split('\n').ToList();
        var at = lines.FindIndex(l => l.StartsWith(CopyMarker));
        if (at < 0) return false;
        var sum = lines[at][CopyMarker.Length..].Trim();
        lines.RemoveAt(at);
        return Sum(string.Join('\n', lines)) == sum;
    }

    // FNV-1a and not SHA: SHA loads the system's OpenSSL, and the bundled runtime aborts the whole program where only OpenSSL 4 is
    // installed (Fedora). The sum only answers "has anybody edited our copy since", so it needs no cryptography.
    static string Sum(string s)
    {
        ulong h = 14695981039346656037;
        foreach (byte b in Encoding.Latin1.GetBytes(s)) h = (h ^ b) * 1099511628211;
        return h.ToString("X16");
    }

    static string Insert(string text, string line)
    {
        var lines = text.Split('\n').ToList();
        var header = lines.FindIndex(l => l.Trim() == "[Desktop Entry]");
        lines.Insert(header + 1, line);
        return string.Join('\n', lines);
    }

    /// <summary>
    /// Sets the two keys that switch an entry, remembering what was there. Switching the other way takes back exactly what was changed,
    /// so twice is the original, byte for byte.
    /// </summary>
    internal static string Switch(string text, bool enable)
    {
        var lines = text.Split('\n').ToList();
        var header = lines.FindIndex(l => l.Trim() == "[Desktop Entry]");
        if (header < 0) return text;
        int End() { int i = lines.FindIndex(header + 1, l => l.TrimStart().StartsWith('[')); return i < 0 ? lines.Count : i; }
        int Find(string key) => lines.FindIndex(header + 1, End() - header - 1, l => l.StartsWith(key) && l[key.Length..].TrimStart().StartsWith('='));
        bool Is(string key, string value) => Find(key) is int i && i >= 0 && lines[i][(lines[i].IndexOf('=') + 1)..].Trim().Equals(value, StringComparison.OrdinalIgnoreCase);
        bool On() => !Is("Hidden", "true") && !Is("X-GNOME-Autostart-enabled", "false");

        if (On() == enable) return text;

        // first take back what an earlier switch of ours changed
        bool restored = false;
        foreach (var key in new[] { "Hidden", "X-GNOME-Autostart-enabled" })
        {
            var was = Find(Marker + key);
            if (was < 0) continue;
            var before = lines[was][(lines[was].IndexOf('=') + 1)..];
            lines.RemoveAt(was);
            var now = Find(key);
            if (now >= 0) { if (before == "<none>") lines.RemoveAt(now); else lines[now] = before; }
            restored = true;
        }
        if (restored && On() == enable) return string.Join('\n', lines);

        void Set(string key, string value)
        {
            var at = Find(key);
            var cr = lines[header].EndsWith('\r') ? "\r" : "";
            var before = at < 0 ? "<none>" : lines[at];
            var line = $"{key}={value}{cr}";
            if (at < 0) { at = header + 1; lines.Insert(at, line); } else lines[at] = line;
            lines.Insert(at + 1, $"{Marker}{key}={before}");
        }
        if (!enable) Set("Hidden", "true");
        else
        {
            if (Is("Hidden", "true")) Set("Hidden", "false");
            if (Is("X-GNOME-Autostart-enabled", "false")) Set("X-GNOME-Autostart-enabled", "true");
        }
        return string.Join('\n', lines);
    }

    // ---- systemd user services ------------------------------------------------------------------------------------------

    static void Services(List<StartupEntry> list)
    {
        var units = Host.Systemctl("--user", "list-unit-files", "--type=service", "--no-legend", "--plain", "--no-pager");
        if (units is not { code: 0 } u) return;                  // no systemd
        var state = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in u.stdout.Split('\n'))
        {
            var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length >= 2) state[f[0]] = f[1];
        }
        var ours = LoadDisabled().Units;
        var shown = state.Where(s => s.Value is "enabled" or "enabled-runtime" || ours.Contains(s.Key) && s.Value == "disabled")
            .Select(s => s.Key).Where(n => !n.Contains('@')).OrderBy(n => n, StringComparer.Ordinal).ToList();
        if (shown.Count == 0) return;

        var info = Show(shown);
        foreach (var unit in shown)
        {
            var p = info.GetValueOrDefault(unit) ?? new();
            var name = unit[..^8];
            // only what this user switched on can be switched off without root (and only that returns to the start)
            bool own = state[unit] == "disabled" || UserEnabled(unit), linked = Linked(unit);
            bool essential = Essential.Any(x => name.StartsWith(x, StringComparison.Ordinal));
            var description = p.GetValueOrDefault("Description");
            var exec = p.GetValueOrDefault("ExecStart") ?? "";
            int at = exec.IndexOf("path=", StringComparison.Ordinal);
            var exe = at < 0 ? null : exec[(at + 5)..].Split(' ')[0];
            int argv = exec.IndexOf("argv[]=", StringComparison.Ordinal);
            var command = argv < 0 ? unit : exec[(argv + 7)..].Split(" ; ")[0];
            list.Add(new StartupEntry
            {
                Name = string.IsNullOrEmpty(description) || description == unit ? name : description,
                Command = command, ExePath = exe, Kind = StartupKind.UserService, Id = unit,
                Enabled = state[unit] != "disabled",
                CanChange = own && !essential && !linked,
                Source = essential ? "Service the desktop needs" : linked ? "Your background service, linked from another folder: switch it with systemctl"
                    : own ? "Your background service" : "Service switched on for all users"
            });
        }
    }

    static Dictionary<string, Dictionary<string, string>> Show(List<string> units)
    {
        var map = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var args = new List<string> { "--user", "show", "--no-pager", "--property=Id,Description,ExecStart" };
        args.AddRange(units);
        if (Host.Systemctl(args.ToArray()) is not { } r) return map;
        foreach (var block in r.stdout.Replace("\r", "").Split("\n\n"))
        {
            var p = new Dictionary<string, string>();
            foreach (var line in block.Split('\n'))
                if (line.IndexOf('=') is int eq && eq > 0) p[line[..eq]] = line[(eq + 1)..];
            if (p.TryGetValue("Id", out var id)) map[id] = p;
        }
        return map;
    }

    static bool UserEnabled(string unit)
    {
        var dir = DesktopFile.ConfigHome + "/systemd/user";
        return Host.Dirs(dir).Where(d => d.EndsWith(".wants") || d.EndsWith(".requires"))
            .Any(d => Host.Entries(dir + "/" + d).Contains(unit));
    }

    /// <summary>"systemctl disable" also removes the link that is the unit file itself, and then nothing is left to switch on.</summary>
    static bool Linked(string unit) => new FileInfo(Host.Real(DesktopFile.ConfigHome + "/systemd/user/" + unit)).LinkTarget != null;

    static bool SetService(string unit, bool enabled)
    {
        if (!unit.EndsWith(".service") || unit.StartsWith('-') || unit.Any(c => char.IsWhiteSpace(c) || c == '/') || Linked(unit)) return false;
        var r = Host.Systemctl("--user", enabled ? "enable" : "disable", unit);
        if (r is not { code: 0 }) { Log.Write($"systemctl {(enabled ? "enable" : "disable")} {unit} failed"); return false; }
        // a switched-off service is no longer listed as enabled: remember it, or it could not be switched back on
        var store = LoadDisabled();
        store.Units.Remove(unit);
        if (!enabled) store.Units.Add(unit);
        SaveDisabled(store);
        return true;
    }

    // ---- measured RAM ----------------------------------------------------------------------------------------------------

    static void MeasureRam(List<StartupEntry> entries, List<ProcInfo> procs)
    {
        var claimed = new HashSet<int>();
        var own = procs.Select(p => (p, d: ProcDetails.Of(p))).Where(x => x.d.Uid == Host.Uid).ToList();

        void Claim(StartupEntry e, Func<ProcDetails, bool> match)
        {
            foreach (var (p, d) in own)
                if (!claimed.Contains(p.Pid) && match(d)) { claimed.Add(p.Pid); e.RamBytes += p.PrivateWs; e.ProcessCount++; }
        }

        // what systemd started has the unit in its cgroup: exact
        foreach (var e in entries)
        {
            if (e.Kind == StartupKind.UserService) Claim(e, d => d.Cgroup.EndsWith("/" + e.Id) || d.Cgroup.Contains("/" + e.Id + "/"));
            else
            {
                var id = e.Id[..^8];
                Claim(e, d => ProcessInsight.AppId(d.Cgroup).id == id);
            }
        }
        // else the program it starts, and what that program started
        foreach (var e in entries.Where(e => e.ProcessCount == 0))
        {
            var args = DesktopFile.ExecArgs(e.Command);
            var program = Host.Leaf(DesktopFile.Program(args));
            if (program == "flatpak" && args.LastOrDefault(a => !a.StartsWith('-') && a.Count(c => c == '.') >= 2) is { } app)
            {
                Claim(e, d => ProcessInsight.AppId(d.Cgroup).id == app);
                continue;
            }
            if (program.Length == 0 || program is "sh" or "bash" or "env" or "python" or "python3" or "systemctl" or "gapplication" or "dbus-send") continue;
            Claim(e, d => d.Program == program || d.Exe != null && Host.Leaf(d.Exe) == program);
        }
    }
}
