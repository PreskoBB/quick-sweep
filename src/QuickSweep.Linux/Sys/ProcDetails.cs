using System.Text.RegularExpressions;
using QuickSweep.Native;

namespace QuickSweep.Core;

/// <summary>
/// What is worth knowing about a process beyond its numbers: command line, program, cgroup, owner. Read when first asked and kept
/// per process, so a scan of a quiet system reads nothing twice. A process that replaced its program (same pid, another name) is read again.
/// </summary>
internal sealed class ProcDetails
{
    public string Name = "";                 // comm
    public uint Uid;
    public bool Kernel;
    string[]? _args;
    string? _exe, _cgroup, _program;
    bool _exeRead, _cgroupRead;
    int _pid;

    static readonly object L = new();
    static readonly Dictionary<(int, long), ProcDetails> Cache = new();
    static int _version;

    static ProcDetails Entry(int pid, long start, string name)
    {
        if (_version != Host.Version) { Cache.Clear(); _version = Host.Version; }
        if (!Cache.TryGetValue((pid, start), out var d) || d.Name != name) Cache[(pid, start)] = d = new ProcDetails { _pid = pid, Name = name, Uid = d?.Uid ?? uint.MaxValue, Kernel = d?.Kernel ?? false };
        return d;
    }

    public static void SetOwner(int pid, long start, uint uid, bool kernel, string name)
    {
        lock (L) { var d = Entry(pid, start, name); d.Uid = uid; d.Kernel = kernel; }
    }

    public static ProcDetails Of(ProcInfo p) { lock (L) return Entry(p.Pid, p.CreateTime, p.Name); }

    /// <summary>Forget processes that no longer exist.</summary>
    public static void Prune(List<ProcInfo> live)
    {
        lock (L)
        {
            if (Cache.Count < live.Count + 50) return;
            var keep = live.Select(p => (p.Pid, p.CreateTime)).ToHashSet();
            foreach (var k in Cache.Keys.Where(k => !keep.Contains(k)).ToList()) Cache.Remove(k);
        }
    }

    /// <summary>The command line. Empty for kernel threads and zombies.</summary>
    public string[] Args
    {
        get
        {
            if (_args != null) return _args;
            var t = Host.ReadText($"/proc/{_pid}/cmdline", 65536);
            return _args = string.IsNullOrEmpty(t) ? Array.Empty<string>() : t.TrimEnd('\0').Split('\0');
        }
    }

    /// <summary>The program file, only known for this user's own processes.</summary>
    public string? Exe
    {
        get
        {
            if (!_exeRead)
            {
                _exeRead = true;
                var target = Host.Link($"/proc/{_pid}/exe");
                if (target != null && target.EndsWith(" (deleted)")) target = target[..^10];          // updated while running
                _exe = target;
            }
            return _exe;
        }
    }

    /// <summary>The systemd cgroup path ("/user.slice/.../app-gnome-firefox-123.scope"), or "".</summary>
    public string Cgroup
    {
        get
        {
            if (!_cgroupRead)
            {
                _cgroupRead = true;
                var lines = Host.ReadText($"/proc/{_pid}/cgroup", 65536)?.Split('\n') ?? Array.Empty<string>();
                var line = lines.FirstOrDefault(l => l.StartsWith("0::")) ?? lines.FirstOrDefault(l => l.Contains(":name=systemd:"));
                _cgroup = line == null ? "" : line[(line.IndexOf(':', line.IndexOf(':') + 1) + 1)..];
            }
            return _cgroup!;
        }
    }

    public string? Environment(string name)
    {
        var t = Host.ReadText($"/proc/{_pid}/environ", 131072);
        if (t == null) return null;
        foreach (var kv in t.Split('\0'))
            if (kv.Length > name.Length && kv[name.Length] == '=' && kv.StartsWith(name, StringComparison.Ordinal))
                return kv[(name.Length + 1)..];
        return null;
    }

    static readonly Regex Interpreter = new(@"^(python[\d.]*|bash|sh|dash|zsh|perl|ruby|node|electron\d*)$");

    /// <summary>What a person would call the program: the file name of the binary, of the script an interpreter runs, or of the Windows exe Wine runs.</summary>
    public string Program
    {
        get
        {
            if (_program != null) return _program;
            var args = Args;
            var first = args.Length > 0 ? args[0] : "";
            if (IsWindowsPath(first)) return _program = WindowsLeaf(first);
            var name = Exe is { } exe ? Host.Leaf(exe) : "";
            if (name.Length == 0 && first.Length > 0)
            {
                // somebody else's process: the command line is all there is, and a rewritten one ("sshd: user") is not a path
                var word = first.Split(' ')[0];
                name = word.EndsWith(':') ? word.TrimEnd(':') : Host.Leaf(first.Split(" -")[0]).TrimStart('-');
            }
            if (name.Length == 0) name = Name;
            if (name.StartsWith("wine") && args.Length > 1 && args.Skip(1).FirstOrDefault(IsWindowsPath) is { } winExe) return _program = WindowsLeaf(winExe);
            if (Interpreter.IsMatch(name) && !RunsText(name, args)
                && args.Skip(1).FirstOrDefault(a => !a.StartsWith('-')) is { } script && (script.Contains('/') || script.Contains('.')))
                name = ScriptName(script) ?? name;
            return _program = name;
        }
    }

    /// <summary>"bash -lc ...", "python3 -m module", "node -e code": what follows is not a script file to take a name from.</summary>
    static bool RunsText(string interpreter, string[] args)
    {
        bool shell = interpreter is "bash" or "sh" or "dash" or "zsh";
        foreach (var a in args.Skip(1))
        {
            if (a.Length < 2 || a[0] != '-') return false;                       // the first plain argument ends the options
            if (a[1] == '-') continue;
            if (shell ? a.Contains('c') : a is "-c" or "-m" or "-e") return true;
        }
        return false;
    }

    /// <summary>"/usr/bin/lutris" is lutris; "main.py" or "app.asar" say nothing, so the folder that holds them does.</summary>
    static string? ScriptName(string script)
    {
        var parts = script.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        var leaf = parts[^1];
        int dot = leaf.LastIndexOf('.');
        if (dot > 0 && leaf[dot..] is ".py" or ".sh" or ".js" or ".pl" or ".rb" or ".asar") leaf = leaf[..dot];
        if (!Nothing.Contains(leaf)) return leaf;
        for (int i = parts.Length - 2; i >= 0; i--)
            if (!Nothing.Contains(parts[i]) && parts[i] is not ("." or "..")) return parts[i];
        return null;
    }

    static readonly HashSet<string> Nothing = new() { "main", "index", "app", "__main__", "run", "server", "resources", "bin", "lib", "dist", "src", "usr", "opt", "share" };

    public static bool IsWindowsPath(string s) => s.Length > 3 && (s[1] == ':' && s[2] is '\\' or '/' && char.IsAsciiLetter(s[0]) || s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && s.Contains('\\'));
    public static string WindowsLeaf(string s) => s[(s.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];
}
