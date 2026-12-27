using QuickSweep.Native;

namespace QuickSweep.Core.Cleaner;

/// <summary>A program that is running now: its pid and every name it goes by.</summary>
internal sealed record RunningProgram(int Pid, uint Uid, string[] Names, string CommandLine);

/// <summary>
/// Everything the cleaner reads about this computer. Tests build one with a home, temp and system folders inside their sandbox,
/// so the real ones are never touched.
/// </summary>
internal sealed class LinuxEnv
{
    public uint Uid;
    /// <summary>The home folder with links resolved, and as the variable names it.</summary>
    public string Home = "", HomeAsSet = "";
    public string Cache = "", Config = "", Data = "", State = "";
    /// <summary>Temporary folders, and how long a thing there must have been unused. /var/tmp is meant to outlive reboots.</summary>
    public (string Path, int Days)[] TmpRoots = { ("/tmp", 7), ("/var/tmp", 30) };
    /// <summary>Flatpak installations named by environment variables.</summary>
    public List<string> FlatpakDirs = new();
    /// <summary>In front of /var, /etc and /snap for the system parts. Empty outside tests.</summary>
    public string SystemRoot = "";
    public Func<DateTime> Now = () => DateTime.UtcNow;
    public Func<IReadOnlyList<RunningProgram>> Programs = ReadPrograms;
    public Func<IReadOnlySet<string>> MountPoints = ReadMountPoints;
    public Func<IReadOnlySet<string>> OpenPaths = ReadOpenPaths;
    /// <summary>uv was told to put links to its cache into environments instead of copies.</summary>
    public bool UvLinks;
    /// <summary>Why the cleaner does nothing at all here, or null.</summary>
    public string? Unusable;

    public static LinuxEnv Current()
    {
        var uid = LinuxFs.geteuid();
        var env = From(Environment.GetEnvironmentVariable, () => LinuxFs.PasswdHome(uid), uid);
        if (Paths.RootRefusal() is { } root) env.Unusable = root;
        return env;
    }

    public static LinuxEnv From(Func<string, string?> get, Func<string?> passwdHome, uint uid)
    {
        var env = new LinuxEnv { Uid = uid };
        var home = Paths.HomeFrom(get, passwdHome);
        if (home == null) { env.Unusable = "there is no home folder"; return env; }
        env.HomeAsSet = home;
        env.Home = LinuxFs.RealPath(home) ?? home;
        if (env.Home == "/") { env.Unusable = "the home folder is /"; return env; }
        env.Cache = env.Emptied(get("XDG_CACHE_HOME"), ".cache");
        env.Config = env.Base(get("XDG_CONFIG_HOME"), ".config");
        env.Data = env.Base(get("XDG_DATA_HOME"), ".local/share");
        env.State = env.Emptied(get("XDG_STATE_HOME"), ".local/state");
        env.UvLinks = get("UV_LINK_MODE") == "symlink";
        foreach (var name in new[] { "FLATPAK_USER_DIR", "FLATPAK_SYSTEM_DIR" })
            if (Paths.Absolute(get(name)) is { } dir) env.FlatpakDirs.Add(dir);
        return env;
    }

    /// <summary>
    /// An XDG base folder, links resolved. A value that is relative, is the home folder or contains it is not believed:
    /// caches would then be looked for among the user's own files.
    /// </summary>
    string Base(string? value, string fallback)
    {
        var path = Paths.Absolute(value) ?? Join(Home, fallback);
        var real = LinuxFs.RealPath(path) ?? path;
        return IsUnder(Home, real) ? Join(Home, fallback) : real;
    }

    /// <summary>
    /// A base folder the cleaner takes things from. On top of that rule: not one that holds the settings, the data or another base
    /// folder, and not the top of a drive.
    /// </summary>
    string Emptied(string? value, string fallback)
    {
        var real = Base(value, fallback);
        bool holds = new[] { ".cache", ".config", ".local/share", ".local/state" }.Any(o => o != fallback && IsUnder(Join(Home, o), real));
        return holds || PathGuard.IsMountParent(real) ? Join(Home, fallback) : real;
    }

    public static string Join(string dir, string name) => dir == "/" ? "/" + name : dir + "/" + name;

    public static bool IsUnder(string path, string root) =>
        root == "/" ? path.StartsWith('/')
        : path.StartsWith(root, StringComparison.Ordinal) && (path.Length == root.Length || path[root.Length] == '/');

    public static string ParentOf(string path)
    {
        int cut = path.LastIndexOf('/');
        return cut <= 0 ? "/" : path[..cut];
    }

    public static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];

    static string? ReadProc(string path, int max = 65536)
    {
        // files in /proc say they are empty; read until the end
        int fd = LinuxFs.Open(path, LinuxFs.O_RDONLY | LinuxFs.O_NONBLOCK);
        if (fd < 0) return null;
        try
        {
            var buf = new byte[max];
            int n = LinuxFs.Read(fd, buf);
            return n < 0 ? null : FsName.FromBytes(buf.AsSpan(0, n));
        }
        finally { LinuxFs.Close(fd); }
    }

    static IEnumerable<int> Pids() =>
        LinuxFs.ListNames("/proc").Select(n => int.TryParse(n, out int pid) ? pid : 0).Where(pid => pid > 0);

    /// <summary>Throws when /proc cannot be listed: "no browser is running" must never be a guess.</summary>
    public static IReadOnlyList<RunningProgram> ReadPrograms()
    {
        var list = new List<RunningProgram>();
        foreach (var pid in Pids())
        {
            var dir = "/proc/" + pid;
            if (LinuxFs.LStat(dir, out var st) != 0) continue;
            var comm = ReadProc(dir + "/comm")?.TrimEnd('\n') ?? "";
            var exe = LinuxFs.ReadLink(dir + "/exe") ?? "";
            var line = ReadProc(dir + "/cmdline") ?? "";
            var argv0 = line.Split('\0')[0];
            list.Add(new RunningProgram(pid, st.Uid, new[] { comm, NameOf(exe.Replace(" (deleted)", "")), NameOf(argv0) }, line.Replace('\0', ' ')));
        }
        if (list.Count == 0) throw new IOException("the list of running programs cannot be read");
        return list;
    }

    /// <summary>Where something is mounted, from /proc/self/mountinfo (spaces and the like are written as \040).</summary>
    public static IReadOnlySet<string> ReadMountPoints()
    {
        var text = ReadProc("/proc/self/mountinfo", 4 << 20) ?? throw new IOException("the list of mounted drives cannot be read");
        return ParseMountInfo(text);
    }

    internal static IReadOnlySet<string> ParseMountInfo(string text)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.Split(' ');
            if (f.Length > 4) set.Add(Unescape(f[4]));
        }
        return set;
    }

    static string Unescape(string s)
    {
        if (!s.Contains('\\')) return s;
        var bytes = FsName.ToBytes(s);
        var o = new List<byte>(bytes.Length);
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] == '\\' && i + 3 < bytes.Length && bytes.AsSpan(i + 1, 3).IndexOfAnyExceptInRange((byte)'0', (byte)'7') < 0)
            {
                o.Add((byte)((bytes[i + 1] - '0') * 64 + (bytes[i + 2] - '0') * 8 + (bytes[i + 3] - '0')));
                i += 3;
            }
            else o.Add(bytes[i]);
        }
        return FsName.FromBytes(o.ToArray());
    }

    /// <summary>
    /// Every path a program of this user has open, runs from, stands in, was started with or listens on. The same facts about
    /// other users' programs cannot be read, and they cannot be using this user's private files.
    /// </summary>
    public static IReadOnlySet<string> ReadOpenPaths()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? p)
        {
            if (p is not { Length: > 1 } || p[0] != '/') return;
            set.Add(p.EndsWith(" (deleted)", StringComparison.Ordinal) ? p[..^10] : p);
        }
        foreach (var pid in Pids())
        {
            var dir = "/proc/" + pid;
            Add(LinuxFs.ReadLink(dir + "/cwd"));
            Add(LinuxFs.ReadLink(dir + "/exe"));
            foreach (var fd in LinuxFs.ListNames(dir + "/fd")) Add(LinuxFs.ReadLink(dir + "/fd/" + fd));
            foreach (var line in (ReadProc(dir + "/maps", 1 << 20) ?? "").Split('\n'))
                if (line.IndexOf('/') is var at and >= 0) Add(line[at..]);
            foreach (var file in new[] { "/cmdline", "/environ" })
                foreach (var word in (ReadProc(dir + file) ?? "").Split('\0'))
                {
                    Add(word);
                    if (word.IndexOfAny(new[] { '=', ':' }) >= 0)
                        foreach (var part in word.Split('=', ':')) Add(part);
                }
        }
        // sockets a program listens on
        foreach (var line in (ReadProc("/proc/net/unix", 4 << 20) ?? "").Split('\n'))
            if (line.IndexOf('/') is var at and >= 0) Add(line[at..]);
        return set;
    }
}
