using System.Text;
using System.Text.RegularExpressions;
using QuickSweep.Native;

namespace QuickSweep.Core.Cleaner;

public readonly record struct GuardResult(bool Allowed, string Reason)
{
    public static GuardResult Ok => new(true, "");
    public static GuardResult Deny(string why) => new(false, why);
}

/// <summary>
/// The hard deny list of the cleaner. Every path is checked before it is offered, and again right before it is deleted.
/// Two kinds of protected place: some are never touched whatever asks (documents, keys, git repositories), and some (the settings
/// and data folders of programs) open only for the exact cache folders a category names. On top of that: a path reached through
/// a link or a mount is refused, and so is a folder that is the same folder as a protected one under another name.
/// </summary>
public sealed class PathGuard
{
    /// <summary>What is protected without any setting, in plain words (shown in Settings).</summary>
    public static readonly string[] BuiltInProtection =
    {
        "Your home folder itself, and other people's home folders",
        "Documents, Desktop, Pictures, Videos, Music, Downloads, Templates, Public and cloud-sync folders, wherever they are",
        "Keys, passwords and wallets (.ssh, .gnupg, keyrings, .password-store, wallet folders)",
        "Settings and data of programs (.config, .local/share, .var, snap), except their named cache folders",
        "Browser profiles (bookmarks, passwords, cookies)",
        "Every git repository",
        "Anything that is mounted, anything that belongs to another user, and the system folders",
        "Folders reached through a link: links are never followed",
    };

    // names that protect a folder wherever it appears
    static readonly string[] NeverNames = { ".git", ".ssh", ".gnupg", ".mozilla", ".password-store", ".thunderbird" };

    readonly LinuxEnv _env;
    readonly List<string> _never = new();       // this folder and everything below
    readonly List<string> _closed = new();      // this folder and everything below, except a category's named folders
    readonly HashSet<string> _tooBroad = new(StringComparer.Ordinal);
    readonly List<(Regex rx, string text)> _patterns = new();
    readonly Dictionary<(ulong, ulong), string> _neverIds = new();
    readonly List<string> _user;

    /// <summary>The protected folders the user added, as written.</summary>
    public IReadOnlyList<string> UserPatterns => _user;

    public PathGuard(AppSettings? s = null) : this(LinuxEnv.Current(), s?.ProtectedFolders ?? new()) { }

    internal PathGuard(LinuxEnv env, IEnumerable<string> userPatterns)
    {
        _env = env;
        _user = userPatterns.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToList();
        var home = env.Home;

        foreach (var h in new[] { env.Home, env.HomeAsSet }.Distinct().Where(h => h.Length > 1))
        {
            foreach (var name in new[]
            {
                ".ssh", ".gnupg", ".pki", ".password-store", ".aws", ".azure", ".kube", ".mozilla", ".thunderbird", ".gnome2",
                ".electrum", ".bitcoin", ".ethereum", ".monero", ".litecoin", ".dogecoin", ".sparrow",
                ".local/share/keyrings", ".local/share/kwalletd", ".local/state/quicksweep", ".config/quicksweep",
                "Documents", "Desktop", "Pictures", "Videos", "Music", "Downloads", "Templates", "Public",
                "Dropbox", "Nextcloud", "OneDrive", "ownCloud",
            }) Never(LinuxEnv.Join(h, name));
            foreach (var name in new[] { ".config", ".local/share", ".local/lib", ".local/bin", ".var/app", "snap", ".cargo", ".gradle", ".m2", ".steam", ".wine" })
                _closed.Add(LinuxEnv.Join(h, name));
            foreach (var name in new[] { "", ".cache", ".config", ".local", ".local/share", ".local/state", ".var", ".var/app", "snap", ".cargo", ".gradle", ".m2", ".npm", ".steam" })
                _tooBroad.Add(name.Length == 0 ? h : LinuxEnv.Join(h, name));
            _tooBroad.Add(LinuxEnv.ParentOf(h));
        }
        foreach (var dir in UserDirs()) Never(dir);
        if (env.Data.Length > 0) { Never(env.Data + "/keyrings"); Never(env.Data + "/kwalletd"); _closed.Add(env.Data); }
        if (env.Config.Length > 0) _closed.Add(env.Config);
        if (env.State.Length > 0) Never(env.State + "/quicksweep");
        foreach (var own in new[] { Paths.Data, Paths.Runtime }) if (own.Length > 1) Never(own);
        foreach (var p in new[] { env.Cache, env.Config, env.Data, env.State }.Concat(env.TmpRoots.Select(t => t.Path))) if (p.Length > 0) _tooBroad.Add(p);
        foreach (var p in new[] { "/", "/home", "/var", "/var/home", "/var/tmp", "/tmp", "/opt", "/mnt", "/media", "/run", "/run/media", "/run/user" }) _tooBroad.Add(p);
        foreach (var system in new[] { "/boot", "/dev", "/proc", "/sys", "/etc", "/usr", "/bin", "/sbin", "/lib", "/lib64", "/lib32", "/root", "/srv", "/var/lib", "/var/log", "/var/cache", "/var/spool", "/nix", "/snap" })
            if (!LinuxEnv.IsUnder(home, system)) _never.Add(system);

        // folders the user added; a line that cannot match anything is skipped loudly rather than "protecting" nothing in silence
        foreach (var p in _user)
        {
            var check = CheckUserPattern(p, env, checkExistence: false);
            if (check.Error != null) { WarnOnce($"protected folder '{p}' ignored: {check.Error}"); continue; }
            _patterns.Add((ToRegex(check.Pattern), p));
            // the part before the first wildcard may lead through a link: the line counts for where it really is, too
            int wild = check.Pattern.IndexOfAny(new[] { '*', '?' });
            if (wild > 0 && check.Pattern.LastIndexOf('/', wild) is var cut and > 0 && LinuxFs.RealPath(check.Pattern[..cut]) is { } start && start != check.Pattern[..cut])
                _patterns.Add((ToRegex((start == "/" ? "" : start) + check.Pattern[cut..]), p));
            if (check.Pattern.IndexOfAny(new[] { '*', '?' }) < 0 && LinuxFs.RealPath(check.Pattern) is { } real)
            {
                _patterns.Add((ToRegex(real), p));
                if (LinuxFs.Stat(real, out var st) == 0) _neverIds[(st.Dev, st.Ino)] = p;
            }
        }
    }

    /// <summary>A never-touch folder: by its name, by where a link leads, and by which folder it is on the disk.</summary>
    void Never(string path)
    {
        _never.Add(path);
        if (LinuxFs.RealPath(path) is not { } real) return;
        // a "Desktop" that is a link to the home folder or above must not protect everything
        if (LinuxEnv.IsUnder(_env.Home, real)) return;
        _never.Add(real);
        if (LinuxFs.Stat(real, out var st) == 0) _neverIds[(st.Dev, st.Ino)] = path;
    }

    /// <summary>The folders of ~/.config/user-dirs.dirs, which may be named in any language or live on another drive.</summary>
    IEnumerable<string> UserDirs()
    {
        if (_env.Config.Length == 0) yield break;
        // dotfile managers make this a link; it is only read, and it only adds protection
        if (LinuxFs.RealPath(_env.Config + "/user-dirs.dirs") is not { } file) yield break;
        if (SafeIo.TryReadSmall(file, 64 * 1024, out var text, out var why) != ReadResult.Ok) { WarnOnce("user-dirs.dirs not read: " + why); yield break; }
        foreach (Match m in Regex.Matches(text, "^\\s*XDG_[A-Z]+_DIR\\s*=\\s*\"((?:\\\\.|[^\"\\\\])*)\"", RegexOptions.Multiline))
        {
            var value = Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1");
            if (value.StartsWith("$HOME", StringComparison.Ordinal)) value = _env.Home + value[5..];
            value = value.TrimEnd('/');
            // "$HOME/" means "this folder is switched off"; it must not protect the whole home folder
            if (value.StartsWith('/') && value.Length > 1 && !LinuxEnv.IsUnder(_env.Home, value)) yield return value;
        }
    }

    static readonly HashSet<string> Warned = new(StringComparer.Ordinal);
    static void WarnOnce(string text) { lock (Warned) { if (Warned.Add(text)) Log.Write(text); } }

    /// <param name="Raw">as the user typed it</param>
    /// <param name="Pattern">home filled in: what is actually matched</param>
    /// <param name="Error">set when the pattern cannot protect anything and is ignored</param>
    /// <param name="Warning">set when it is fine but matches no folder right now</param>
    public readonly record struct PatternCheck(string Raw, string Pattern, string? Error, string? Warning);

    /// <summary>
    /// Judges one protected-folder line the way the guard will read it: a full path (or ~/...), where * stands for part of a
    /// name, ? for one character and ** for any number of folders.
    /// </summary>
    public static PatternCheck CheckUserPattern(string? raw, bool checkExistence = true)
        => CheckUserPattern(raw, LinuxEnv.Current(), checkExistence);

    internal static PatternCheck CheckUserPattern(string? raw, LinuxEnv env, bool checkExistence)
    {
        raw ??= "";
        string p = PatternScan.Fill(raw.Trim().Trim('"').Trim(), env);
        PatternCheck Bad(string why) => new(raw, p, why, null);
        if (p.Length == 0) return Bad("empty line");
        if (p[0] != '/') return Bad("not a full path. Start with / or ~/, for example ~/Important (a relative path or a bare folder name matches nothing)");
        var segs = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Any(s => s is "." or "..")) return Bad("'.' and '..' are not allowed");
        if (segs.Length == 0) return Bad("protects the whole computer: name a folder");
        p = "/" + string.Join('/', segs);
        if (p.Contains("$HOME") || p.Contains("${")) return Bad("only ~ and $HOME at the start of the line are understood");
        string? warn = null;
        if (checkExistence && !(p.IndexOfAny(new[] { '*', '?' }) < 0 ? LinuxFs.LStat(p, out _) == 0 : PatternScan.Matches(p.EndsWith("/**") ? p[..^3] : p, env).Count > 0))
            warn = "no folder matches it right now. It will protect one if it appears later, so check the spelling";
        return new PatternCheck(raw, p, null, warn);
    }

    static Regex ToRegex(string pattern)
    {
        // each pattern protects the matching folder and everything below it
        var sb = new StringBuilder("^");
        foreach (var seg in pattern.Split('/', StringSplitOptions.RemoveEmptyEntries))
            sb.Append('/').Append(seg == "**" ? "(?:[^/]+/)*[^/]+" : Regex.Escape(seg).Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]"));
        return new Regex(sb.Append(@"(?:/.*)?\z").ToString(), RegexOptions.CultureInvariant | RegexOptions.Singleline);
    }

    /// <summary>A full path without "." or "..". Null when it is not one.</summary>
    public static string? Normalize(string path)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '/' || path.Contains('\0')) return null;
        var segs = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segs.Any(s => s is "." or "..") ? null : "/" + string.Join('/', segs);
    }

    /// <summary>The rules that can be told from the path alone.</summary>
    public GuardResult Check(string path) => Check(path, null);

    /// <param name="openings">the folders a category names inside places that are otherwise closed</param>
    internal GuardResult Check(string path, IReadOnlyList<string>? openings)
    {
        if (_env.Unusable != null) return GuardResult.Deny(_env.Unusable);
        if (Normalize(path) is not { } p) return GuardResult.Deny("not a full, plain path");
        if (p == "/") return GuardResult.Deny("the whole computer is never cleaned");
        if (_tooBroad.Contains(p) || IsMountParent(p)) return GuardResult.Deny("too broad: " + p);
        foreach (var z in _never) if (LinuxEnv.IsUnder(p, z)) return GuardResult.Deny($"protected location ({z})");
        foreach (var seg in p.Split('/'))
            if (NeverNames.Contains(seg)) return GuardResult.Deny($"protected: {seg}");
        foreach (var (rx, text) in _patterns) if (rx.IsMatch(p)) return GuardResult.Deny($"protected by your rule '{text}'");
        foreach (var z in _closed)
        {
            if (!LinuxEnv.IsUnder(p, z)) continue;
            if (openings == null || !openings.Any(o => o != z && LinuxEnv.IsUnder(o, z) && LinuxEnv.IsUnder(p, o)))
                return GuardResult.Deny($"program settings and data are protected ({z})");
        }
        return GuardResult.Ok;
    }

    /// <summary>A file inside an item: only a line the user wrote can name one.</summary>
    internal GuardResult CheckFile(string path)
    {
        foreach (var (rx, text) in _patterns) if (rx.IsMatch(path)) return GuardResult.Deny($"protected by your rule '{text}'");
        return GuardResult.Ok;
    }

    internal static bool IsMountParent(string p)
    {
        var s = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return (s.Length == 2 && s[0] is "home" or "mnt" or "media")
            || (s.Length == 3 && s[0] == "media")
            || (s.Length is 3 or 4 && s[0] == "run" && s[1] == "media");
    }

    /// <summary>
    /// The rules that need the disk: no link on the way, no mount between the home folder and the item, and no folder on the
    /// way that is a protected folder under another name. A link as the item itself is fine: only the link would be removed.
    /// </summary>
    internal GuardResult CheckLocation(string path, IReadOnlySet<string> mounts)
    {
        if (Normalize(path) is not { } p) return GuardResult.Deny("not a full, plain path");
        var segs = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var at = "";
        for (int i = 0; i < segs.Length; i++)
        {
            at += "/" + segs[i];
            bool item = i == segs.Length - 1;
            int r = LinuxFs.LStat(at, out var st);
            if (r == -LinuxFs.ENOENT) break;
            if (r != 0) return GuardResult.Deny($"cannot be inspected ({at}): {LinuxFs.Explain(r)}");
            if (st.IsLink && !item) return GuardResult.Deny($"sits inside a linked folder ({at})");
            if (_neverIds.TryGetValue((st.Dev, st.Ino), out var same)) return GuardResult.Deny($"is the same folder as the protected {same}");
            // the home folder and the way to the cache folder may be drives of their own; nothing below them may be
            bool belowHome = LinuxEnv.IsUnder(at, _env.Home) && at != _env.Home && !LinuxEnv.IsUnder(_env.Cache, at);
            if ((item || belowHome) && mounts.Contains(at)) return GuardResult.Deny($"is a mounted file system ({at})");
        }
        return GuardResult.Ok;
    }

    /// <summary>A folder under a tree that is about to be emptied: would deleting it take something protected along?</summary>
    internal GuardResult CheckInside(string path, FsStat st, IReadOnlyList<string>? openings)
        => _neverIds.TryGetValue((st.Dev, st.Ino), out var same) ? GuardResult.Deny("is the same folder as the protected " + same) : Check(path, openings);

    /// <summary>Like <see cref="Check(string)"/> but also looks at the disk and everything inside the folder.</summary>
    public GuardResult CheckTree(string path, CancellationToken ct = default)
    {
        var r = Check(path);
        if (!r.Allowed) return r;
        var mounts = _env.MountPoints();
        var where = CheckLocation(path, mounts);
        if (!where.Allowed) return where;
        var look = TreeInspector.Inspect(Normalize(path)!, this, null, mounts, _env.Uid, ct);
        return look.Deny is { } why ? GuardResult.Deny(why) : GuardResult.Ok;
    }
}
