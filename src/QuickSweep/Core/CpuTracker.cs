using QuickSweep.Native;

namespace QuickSweep.Core;

/// <summary>Per-process CPU use from the deltas between two process-table reads (percent of ONE core).</summary>
public sealed class CpuTracker
{
    Dictionary<(int, long), long> _prev = new();
    long _prevTick;
    public IReadOnlyDictionary<(int, long), double> Pct { get; private set; } = new Dictionary<(int, long), double>();
    public static int Cores { get; } = Math.Max(1, Environment.ProcessorCount);

    public void Update(List<ProcInfo> procs)
    {
        long now = Environment.TickCount64;
        double elapsed100ns = (now - _prevTick) * 10_000.0;
        var next = new Dictionary<(int, long), long>(procs.Count);
        var pct = new Dictionary<(int, long), double>(procs.Count);
        foreach (var p in procs)
        {
            var k = (p.Pid, p.CreateTime);
            next[k] = p.CpuTime;
            if (_prevTick != 0 && elapsed100ns > 0 && _prev.TryGetValue(k, out long before))
                pct[k] = Math.Max(0, 100.0 * (p.CpuTime - before) / elapsed100ns);
        }
        _prev = next; _prevTick = now; Pct = pct;
    }

    public double Of(ProcInfo p) => Pct.TryGetValue((p.Pid, p.CreateTime), out var v) ? v : 0;
    /// <summary>Share of the whole CPU (all cores), percent.</summary>
    public double ShareOf(ProcInfo p) => Of(p) / Cores;
}
