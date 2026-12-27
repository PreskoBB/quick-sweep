using QuickSweep.Native;

namespace QuickSweep.Core;

public sealed class DriveStat
{
    public string Letter = "";
    public string Label = "";
    public long Total, Free;
    public bool Low;   // under the low-space threshold
}

public sealed class MemoryStats
{
    public long Total, Available, InUse, Commit, CommitLimit, KernelPaged, KernelNonpaged;
    public long Modified, Standby, Free, Compressed;
    public bool ListsKnown;
    public double UsedPct => Total == 0 ? 0 : 100.0 * InUse / Total;
    public double CommitPct => CommitLimit == 0 ? 0 : 100.0 * Commit / CommitLimit;
    public long KernelPool => KernelPaged + KernelNonpaged;
}

public sealed class Telemetry
{
    public DateTime Time = DateTime.Now;
    public double? CpuTemp, CpuPower, CpuClock;
    public double CpuLoad;
    public GpuReading? Gpu;
    public MemoryStats Mem = new();
    public DriveStat[] Drives = Array.Empty<DriveStat>();
    public TimeSpan Uptime;
    public double? RouterMs, NetMs;
    public bool RouterLost, NetLost;
    public string CpuStatus = "";
}
