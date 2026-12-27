using QuickSweep.Native;

namespace QuickSweep.Core;

public sealed partial class GpuMonitor
{
    /// <summary>The sources of a real PC, in the order of the chain.</summary>
    public static GpuMonitor CreateDefault()
        => new(new WindowsGpuLister(), new IGpuSource[] { new NvidiaGpuSource(), new LhmGpuSource(), new CounterGpuSource() });
}
