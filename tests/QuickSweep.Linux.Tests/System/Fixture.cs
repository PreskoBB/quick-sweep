using QuickSweep.Core;
using QuickSweep.Native;

namespace QuickSweep.Linux.Tests.SystemParts;

/// <summary>
/// A copy of a Linux layout in a scratch folder, which the app then reads as "/". A symbolic link is written as a plain file holding its
/// target. Everything under test reads through one static door, so these tests run one at a time (the "system" collection).
/// </summary>
public sealed class Fixture : IDisposable
{
    public readonly string Root;
    public readonly Dictionary<string, string> Env = new() { ["PATH"] = "/usr/local/bin:/usr/bin", ["LANG"] = "en_US.UTF-8" };
    public readonly Dictionary<string, (long total, long free)> Disks = new();
    public Func<IReadOnlyList<string>, (int code, string stdout)?>? Systemctl;

    public Fixture()
    {
        var tmp = Environment.GetEnvironmentVariable("QUICKSWEEP_TEST_TMP") is { Length: > 0 } t ? t : Path.GetTempPath();
        Root = Path.Combine(tmp, "qs-linux-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(Root);
        Use();
    }

    public void Use() => Host.Use(Root, "/home/ann", Env, 1000,
        p => Disks.TryGetValue(p, out var d) ? d : null, a => Systemctl?.Invoke(a));

    public string Real(string path) => Path.Combine(Root, path.TrimStart('/'));

    public Fixture File(string path, string content)
    {
        var real = Real(path);
        Directory.CreateDirectory(Path.GetDirectoryName(real)!);
        System.IO.File.WriteAllText(real, content);
        return this;
    }

    public Fixture Dir(string path) { Directory.CreateDirectory(Real(path)); return this; }
    public Fixture Link(string path, string target) => File(path, target);
    public string Read(string path) => System.IO.File.ReadAllText(Real(path));
    public bool Exists(string path) => System.IO.File.Exists(Real(path));
    public void Delete(string path) { var r = Real(path); if (Directory.Exists(r)) Directory.Delete(r, true); else System.IO.File.Delete(r); }

    /// <summary>One process: /proc/PID with stat, status, cmdline, cgroup and the exe link, in the kernel's formats.</summary>
    public Fixture Proc(int pid, string comm, int parent = 1, long rssKb = 1000, string? exe = null, string[]? args = null, string? cgroup = null,
        uint uid = 1000, long start = -1, long ticks = 0, bool kernel = false, long shmemKb = 0, long swapKb = 0)
    {
        var dir = "/proc/" + pid;
        uint flags = kernel ? 0x00208040u : 0x00400000u;
        if (start < 0) start = 1000 + pid;
        File(dir + "/stat", $"{pid} ({comm}) S {parent} {pid} {pid} 0 -1 {flags} 0 0 0 0 {ticks} 0 0 0 20 0 1 0 {start} 0 {rssKb / 4} 18446744073709551615\n");
        var status = $"Name:\t{comm}\nUmask:\t0022\nState:\tS (sleeping)\nTgid:\t{pid}\nPid:\t{pid}\nPPid:\t{parent}\nUid:\t{uid}\t{uid}\t{uid}\t{uid}\nGid:\t{uid}\t{uid}\t{uid}\t{uid}\n";
        if (!kernel) status += $"VmPeak:\t{rssKb * 2} kB\nVmSize:\t{rssKb * 2} kB\nVmRSS:\t{rssKb + shmemKb + 100} kB\nRssAnon:\t{rssKb} kB\nRssFile:\t100 kB\nRssShmem:\t{shmemKb} kB\nVmData:\t{rssKb} kB\nVmSwap:\t{swapKb} kB\n";
        File(dir + "/status", status + "Threads:\t1\n");
        File(dir + "/cmdline", args == null ? (kernel ? "" : (exe ?? comm) + "\0") : string.Concat(args.Select(a => a + "\0")));
        if (cgroup != null) File(dir + "/cgroup", "0::" + cgroup + "\n");
        if (exe != null) Link(dir + "/exe", exe);
        return this;
    }

    public List<ProcInfo> Procs() => ProcessTable.Read();

    public void Dispose()
    {
        Host.Reset();
        try { Directory.Delete(Root, true); } catch { }
    }
}
