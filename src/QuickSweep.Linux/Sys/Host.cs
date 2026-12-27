using System.Globalization;
using System.Runtime.InteropServices;

namespace QuickSweep.Core;

/// <summary>
/// The one door to the Linux machine: every read of /proc, /sys, /etc, /run and /dev goes through here, so tests can point it at a folder
/// that holds a copy of a real layout. Paths are written as on Linux ("/proc/stat"). Nothing here throws: a file that is missing, gone
/// between listing and reading, or unreadable reads as null.
/// </summary>
internal static class Host
{
    /// <summary>"/" on a real system; a fixture folder in tests. Every cache of what was found is reset when it changes.</summary>
    public static string Root { get; private set; } = "/";
    public static bool IsFixture => Root != "/";
    /// <summary>Counts root changes, so parts that cache what they found can notice.</summary>
    public static int Version { get; private set; }

    /// <summary>The user's home, a Linux path. Fixtures set it.</summary>
    public static string Home { get; private set; } = Environment.GetEnvironmentVariable("HOME") ?? "";
    static Dictionary<string, string>? _env;
    static Func<string, (long total, long free)?> _statfs = StatFsReal;
    static Func<IReadOnlyList<string>, (int code, string stdout)?> _systemctl = SystemctlReal;
    static uint? _uid;

    public static string? Env(string name)
    {
        if (_env != null) return _env.TryGetValue(name, out var v) ? v : null;
        var e = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrEmpty(e) ? null : e;
    }

    public static uint Uid => _uid ??= IsFixture || !OperatingSystem.IsLinux() ? 1000 : getuid();
    [DllImport("libc")] static extern uint getuid();

    public static (long total, long free)? StatFs(string mountPoint) => _statfs(mountPoint);
    public static (int code, string stdout)? Systemctl(params string[] args) => _systemctl(args);

    /// <summary>Tests only: everything from a folder instead of the machine. Call <see cref="Reset"/> afterwards.</summary>
    public static void Use(string root, string home = "/home/user", Dictionary<string, string>? env = null, uint uid = 1000,
        Func<string, (long total, long free)?>? statfs = null, Func<IReadOnlyList<string>, (int code, string stdout)?>? systemctl = null)
    {
        Root = root; Home = home; _uid = uid; _env = env ?? new();
        _statfs = statfs ?? (_ => null);
        _systemctl = systemctl ?? (_ => null);
        Version++;
    }

    public static void Reset()
    {
        Root = "/"; Home = Environment.GetEnvironmentVariable("HOME") ?? ""; _uid = null; _env = null;
        _statfs = StatFsReal; _systemctl = SystemctlReal;
        Version++;
    }

    /// <summary>Where a Linux path really is.</summary>
    public static string Real(string path) => Root == "/" ? path : Path.Combine(Root, path.TrimStart('/'));

    // ---- reading ----------------------------------------------------------------------------------------------------

    public static string? ReadText(string path, int maxBytes = 4_000_000)
    {
        try
        {
            using var f = new FileStream(Real(path), new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.ReadWrite | FileShare.Delete, BufferSize = 0 });
            var buf = new byte[4096];
            int n = 0;
            while (true)
            {
                if (n == buf.Length) { if (n >= maxBytes) break; Array.Resize(ref buf, Math.Min(buf.Length * 2, maxBytes)); }
                int got = f.Read(buf, n, buf.Length - n);
                if (got <= 0) break;
                n += got;
            }
            return System.Text.Encoding.UTF8.GetString(buf, 0, n);
        }
        catch { return null; }
    }

    /// <summary>The trimmed content of a one-value file, or null.</summary>
    public static string? Read1(string path)
    {
        var t = ReadText(path, 65536);
        return t?.Trim();
    }

    public static long? ReadLong(string path)
        => long.TryParse(Read1(path), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    public static bool Exists(string path) => File.Exists(Real(path)) || Directory.Exists(Real(path));
    public static bool DirExists(string path) => Directory.Exists(Real(path));

    /// <summary>Names (not paths) of the folders in a folder, links to folders included. Sorted, so "first" is the same every time.</summary>
    public static string[] Dirs(string path) => List(path, static d => Directory.GetDirectories(d));
    public static string[] Files(string path) => List(path, static d => Directory.GetFiles(d));
    public static string[] Entries(string path) => List(path, static d => Directory.GetFileSystemEntries(d));

    static string[] List(string path, Func<string, string[]> get)
    {
        try
        {
            var real = Real(path);
            if (!Directory.Exists(real)) return Array.Empty<string>();
            var names = get(real).Select(Path.GetFileName).ToArray()!;
            Array.Sort(names!, StringComparer.Ordinal);
            return names!;
        }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>What a symbolic link points at (as written in it), or null. In a fixture a link is a plain file holding its target.</summary>
    public static string? Link(string path)
    {
        try
        {
            var real = Real(path);
            var t = new FileInfo(real).LinkTarget;
            if (t != null) return t;
            if (IsFixture && File.Exists(real)) return File.ReadAllText(real).Trim();
            return null;
        }
        catch { return null; }
    }

    /// <summary>The last part of a path, whatever the platform thinks a separator is.</summary>
    public static string Leaf(string path)
    {
        var t = path.TrimEnd('/');
        int i = t.LastIndexOf('/');
        return i < 0 ? t : t[(i + 1)..];
    }

    // ---- the two things that are not files ----------------------------------------------------------------------------

    static (long total, long free)? StatFsReal(string mountPoint)
    {
        try { var d = new DriveInfo(mountPoint); return d.TotalSize > 0 ? (d.TotalSize, d.AvailableFreeSpace) : null; }
        catch { return null; }
    }

    static (int code, string stdout)? SystemctlReal(IReadOnlyList<string> args)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("systemctl") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(psi);
            if (p == null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            var errors = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(10_000)) { try { p.Kill(true); } catch { } return null; }
            errors.Wait(1000);
            return (p.ExitCode, output.Wait(1000) ? output.Result : "");
        }
        catch { return null; }   // no systemd
    }
}
