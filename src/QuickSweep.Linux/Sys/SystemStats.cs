using System.Globalization;

namespace QuickSweep.Core;

/// <summary>Quick Sweep never needs root on Linux: everything it shows can be read by a normal user, and what cannot is said so.</summary>
public static class Elevation
{
    public static bool IsElevated => true;          // "may read drive health": yes, through UDisks2
}

/// <summary>
/// Cheap whole-system counters. MemoryStats on Linux: InUse = Total - Available. Standby = page cache and reclaimable slab that can be
/// dropped (without tmpfs/shared memory and dirty pages, so it does not count them twice), Free = MemFree, Modified = dirty pages,
/// Compressed = what zram/zswap holds in RAM, KernelNonpaged = unreclaimable slab + page tables + kernel stacks, KernelPaged = 0,
/// Commit/CommitLimit = used RAM + swap of RAM + swap (what can really run out).
/// </summary>
public sealed class SystemStats
{
    long _prevIdle, _prevTotal;
    bool _have;

    /// <summary>Busy share of all cores since the last call (0 the first time).</summary>
    public double ReadCpuLoad()
    {
        var text = Host.ReadText("/proc/stat");
        if (text == null) return 0;
        int eol = text.IndexOf('\n');
        var f = (eol < 0 ? text : text[..eol]).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (f.Length < 5 || f[0] != "cpu") return 0;
        long total = 0, idle = 0;
        // user nice system idle iowait irq softirq steal; guest time is already inside user and nice
        for (int i = 1; i < Math.Min(f.Length, 9); i++)
        {
            if (!long.TryParse(f[i], out var v)) return 0;
            total += v;
            if (i is 4 or 5) idle += v;
        }
        double load = 0;
        if (_have && total > _prevTotal) load = Math.Clamp(100.0 * ((total - _prevTotal) - (idle - _prevIdle)) / (total - _prevTotal), 0, 100);
        _prevTotal = total; _prevIdle = idle; _have = true;
        return load;
    }

    /// <summary>Linux has no "Memory Compression" process: what is compressed comes from the kernel (see <see cref="ReadMemory"/>).</summary>
    public void SetCompressed(long bytes) { }

    public MemoryStats ReadMemory()
    {
        var m = new MemoryStats();
        var info = Meminfo();
        if (info.Count == 0) return m;
        long Kb(string key) => info.TryGetValue(key, out var v) ? v * 1024 : 0;

        m.Total = Kb("MemTotal");
        m.Available = info.ContainsKey("MemAvailable") ? Kb("MemAvailable") : Kb("MemFree") + Kb("Cached") + Kb("Buffers");
        m.InUse = Math.Max(0, m.Total - m.Available);
        m.Free = Kb("MemFree");
        m.Modified = Kb("Dirty") + Kb("Writeback");
        m.Standby = Math.Max(0, Kb("Cached") + Kb("Buffers") + Kb("SReclaimable") - Kb("Shmem") - m.Modified);
        m.KernelPaged = 0;
        m.KernelNonpaged = Kb("SUnreclaim") + Kb("PageTables") + Kb("KernelStack");
        m.CommitLimit = m.Total + Kb("SwapTotal");
        m.Commit = m.InUse + Math.Max(0, Kb("SwapTotal") - Kb("SwapFree"));
        m.Compressed = Kb("Zswap") + ZramInRam();
        m.ListsKnown = true;
        return m;
    }

    static Dictionary<string, long> Meminfo()
    {
        var map = new Dictionary<string, long>(64);
        if (Host.ReadText("/proc/meminfo") is not { } text) return map;
        foreach (var line in text.Split('\n'))
        {
            int colon = line.IndexOf(':');
            if (colon < 0) continue;
            var rest = line.AsSpan(colon + 1).Trim();
            int space = rest.IndexOf(' ');
            if (long.TryParse(space < 0 ? rest : rest[..space], out var v)) map[line[..colon]] = v;
        }
        return map;
    }

    /// <summary>mm_stat's third number: the memory zram really occupies (the pages it holds, compressed).</summary>
    static long ZramInRam()
    {
        long sum = 0;
        foreach (var d in Host.Dirs("/sys/block").Where(d => d.StartsWith("zram")))
        {
            var f = Host.Read1($"/sys/block/{d}/mm_stat")?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f is { Length: >= 3 } && long.TryParse(f[2], out var used)) sum += used;
        }
        return sum;
    }

    /// <summary>Real local file systems, one entry per device (btrfs subvolumes and bind mounts once). Letter = the mount point.</summary>
    public static DriveStat[] ReadDrives(int lowGb)
    {
        var list = new List<DriveStat>();
        var labels = Mounts.Labels();
        foreach (var m in Mounts.Drives())
        {
            if (Host.StatFs(m.Point) is not { } s || s.total <= 0) continue;
            list.Add(new DriveStat
            {
                Letter = m.Point,
                Label = labels.TryGetValue(m.Device, out var l) ? l : "",
                Total = s.total, Free = s.free, Low = s.free < lowGb * 1024L * 1024 * 1024
            });
        }
        return list.ToArray();
    }

    public static TimeSpan Uptime()
    {
        var t = Host.Read1("/proc/uptime");
        var first = t?.Split(' ')[0];
        return double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s >= 0 ? TimeSpan.FromSeconds(s) : TimeSpan.Zero;
    }
}
