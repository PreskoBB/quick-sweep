namespace QuickSweep.Core;

/// <summary>One .desktop file: the keys of its [Desktop Entry] group.</summary>
internal sealed class DesktopFile
{
    public readonly Dictionary<string, string> Keys = new(StringComparer.Ordinal);
    public string Id = "", Path = "";

    public static DesktopFile? Read(string path)
    {
        var text = Host.ReadText(path, 262144);
        if (text == null) return null;
        var f = Parse(text);
        if (f == null) return null;
        f.Path = path;
        var leaf = Host.Leaf(path);
        f.Id = leaf.EndsWith(".desktop") ? leaf[..^8] : leaf;
        return f;
    }

    public static DesktopFile? Parse(string text)
    {
        var f = new DesktopFile();
        bool inside = false, seen = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r').TrimStart();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '[') { inside = line.TrimEnd() == "[Desktop Entry]"; seen |= inside; continue; }
            if (!inside) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            f.Keys.TryAdd(line[..eq].TrimEnd(), line[(eq + 1)..].Trim());
        }
        return seen ? f : null;
    }

    public string? Get(string key) => Keys.TryGetValue(key, out var v) ? v : null;
    public bool Is(string key, bool value) => string.Equals(Get(key), value ? "true" : "false", StringComparison.OrdinalIgnoreCase);
    public IEnumerable<string> List(string key) => (Get(key) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>"Name[bg_BG]", then "Name[bg]", then "Name", after LC_ALL, LC_MESSAGES and LANG.</summary>
    public string? Localized(string key)
    {
        var locale = Host.Env("LC_ALL") ?? Host.Env("LC_MESSAGES") ?? Host.Env("LANG") ?? "";
        locale = locale.Split('.')[0];
        int at = locale.IndexOf('@');
        if (at >= 0) locale = locale[..at];
        if (locale.Length > 0 && locale is not ("C" or "POSIX"))
        {
            if (Get($"{key}[{locale}]") is { } full) return full;
            int us = locale.IndexOf('_');
            if (us > 0 && Get($"{key}[{locale[..us]}]") is { } lang) return lang;
        }
        return Get(key);
    }

    public string Name => Unescape(Localized("Name") ?? Id);

    public static string Unescape(string s) => s.Replace("\\s", " ").Replace("\\n", " ").Replace("\\t", " ").Replace("\\\\", "\\");

    /// <summary>The program and arguments of Exec, quotes honoured, field codes (%f %U ...) dropped.</summary>
    public static List<string> ExecArgs(string exec)
    {
        var args = new List<string>();
        var cur = new System.Text.StringBuilder();
        bool quoted = false, any = false;
        for (int i = 0; i < exec.Length; i++)
        {
            char c = exec[i];
            if (quoted)
            {
                if (c == '\\' && i + 1 < exec.Length) cur.Append(exec[++i]);
                else if (c == '"') quoted = false;
                else cur.Append(c);
            }
            else if (c == '"') { quoted = true; any = true; }
            else if (c is ' ' or '\t') { if (any) { args.Add(cur.ToString()); cur.Clear(); any = false; } }
            else { cur.Append(c); any = true; }
        }
        if (any) args.Add(cur.ToString());
        args.RemoveAll(a => a.Length == 2 && a[0] == '%' && a[1] != '%');
        return args;
    }

    /// <summary>The program that really starts: past "env VAR=x" and leading VAR=x.</summary>
    public static string Program(IReadOnlyList<string> exec)
    {
        int i = 0;
        if (exec.Count > 0 && Host.Leaf(exec[0]) == "env")
        {
            i++;
            while (i < exec.Count && exec[i].StartsWith('-')) i += exec[i] is "-u" or "--unset" or "-C" or "--chdir" ? 2 : 1;
        }
        while (i < exec.Count && Assignment(exec[i])) i++;
        return i < exec.Count ? exec[i] : "";

        static bool Assignment(string a) => a.IndexOf('=') is int eq && eq > 0 && a[..eq].All(c => char.IsLetterOrDigit(c) || c == '_');
    }

    public static string DataHome => Host.Env("XDG_DATA_HOME") ?? Host.Home + "/.local/share";
    public static string ConfigHome => Host.Env("XDG_CONFIG_HOME") ?? Host.Home + "/.config";
    static string[] Split(string? value, string fallback) => (value ?? fallback).Split(':', StringSplitOptions.RemoveEmptyEntries);
    public static string[] DataDirs => Split(Host.Env("XDG_DATA_DIRS"), "/usr/local/share:/usr/share");
    public static string[] ConfigDirs => Split(Host.Env("XDG_CONFIG_DIRS"), "/etc/xdg");

    /// <summary>Where "quicksweep" or "firefox" is: an absolute path, or the first hit on PATH; null when it is nowhere.</summary>
    public static string? FindProgram(string program)
    {
        if (program.Length == 0) return null;
        if (program.Contains('/')) return Host.Exists(program) ? program : null;
        foreach (var dir in Split(Host.Env("PATH"), "/usr/local/bin:/usr/bin:/bin"))
        {
            var p = dir.TrimEnd('/') + "/" + program;
            if (Host.Exists(p)) return p;
        }
        return null;
    }
}

/// <summary>The installed applications (their .desktop files), found by id or by the program they start.</summary>
internal static class DesktopApps
{
    static readonly object L = new();
    static Dictionary<string, DesktopFile> _byId = new(StringComparer.OrdinalIgnoreCase);
    static Dictionary<string, DesktopFile> _byProgram = new(StringComparer.OrdinalIgnoreCase);
    static DateTime _loaded = DateTime.MinValue;
    static int _version = -1;

    /// <summary>Programs that start many different things: never an application's name.</summary>
    static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    { "env", "sh", "bash", "flatpak", "snap", "python", "python3", "perl", "ruby", "node", "java", "wine", "mono", "electron", "xdg-open", "gtk-launch", "gio", "dbus-launch", "pkexec", "sudo", "true", "systemctl" };

    /// <summary>Binaries named differently from what their .desktop file starts.</summary>
    static readonly (string program, string[] ids)[] Aliases =
    {
        ("chrome", new[] { "google-chrome", "com.google.Chrome" }),
        ("msedge", new[] { "microsoft-edge", "com.microsoft.Edge" }),
        ("brave", new[] { "brave-browser", "com.brave.Browser" }),
        ("firefox-bin", new[] { "firefox", "org.mozilla.firefox" }),
        ("firefox", new[] { "org.mozilla.firefox", "firefox_firefox" }),
        ("chromium-browser", new[] { "chromium-browser", "chromium", "org.chromium.Chromium" }),
        ("vivaldi-bin", new[] { "vivaldi-stable", "com.vivaldi.Vivaldi" }),
        ("steamwebhelper", new[] { "steam", "com.valvesoftware.Steam" }),
    };

    static void Load()
    {
        if (_version == Host.Version && DateTime.UtcNow - _loaded < TimeSpan.FromMinutes(5)) return;
        _version = Host.Version; _loaded = DateTime.UtcNow;
        var byId = new Dictionary<string, DesktopFile>(StringComparer.OrdinalIgnoreCase);
        var dirs = new List<string> { DesktopFile.DataHome, DesktopFile.DataHome + "/flatpak/exports/share" };
        dirs.AddRange(DesktopFile.DataDirs);
        dirs.Add("/var/lib/flatpak/exports/share");
        dirs.Add("/var/lib/snapd/desktop");
        foreach (var dir in dirs.Distinct())
        {
            var apps = dir.TrimEnd('/') + "/applications";
            foreach (var f in Host.Files(apps))
                if (f.EndsWith(".desktop") && !byId.ContainsKey(f[..^8]) && DesktopFile.Read(apps + "/" + f) is { } d) byId[d.Id] = d;
        }
        var byProgram = new Dictionary<string, DesktopFile>(StringComparer.OrdinalIgnoreCase);
        // visible entries first: a hidden helper must not give its name to the application
        foreach (var d in byId.Values.Where(d => d.Get("Type") is null or "Application").OrderBy(d => d.Is("NoDisplay", true)).ThenBy(d => d.Id.Length).ThenBy(d => d.Id, StringComparer.Ordinal))
        {
            var program = Host.Leaf(DesktopFile.Program(DesktopFile.ExecArgs(d.Get("Exec") ?? "")));
            if (program.Length > 0 && !Generic.Contains(program)) byProgram.TryAdd(program, d);
            if (d.Get("StartupWMClass") is { Length: > 0 } wm && !Generic.Contains(wm)) byProgram.TryAdd(wm, d);
        }
        _byId = byId; _byProgram = byProgram;
    }

    public static DesktopFile? ById(string id)
    {
        lock (L) { Load(); return _byId.TryGetValue(id, out var d) ? d : null; }
    }

    public static DesktopFile? ByProgram(string program)
    {
        lock (L)
        {
            Load();
            if (Generic.Contains(program)) return null;
            foreach (var (p, ids) in Aliases)
                if (p.Equals(program, StringComparison.OrdinalIgnoreCase))
                    foreach (var id in ids)
                        if (_byId.TryGetValue(id, out var alias)) return alias;
            if (_byProgram.TryGetValue(program, out var d)) return d;
            return _byId.TryGetValue(program, out d) ? d : null;
        }
    }
}
