namespace QuickSweep.Core;

public sealed partial class GpuMonitor
{
    public static GpuMonitor CreateDefault() => new(new LinuxGpuLister(), new IGpuSource[] { new NvidiaGpuSource(), new SysfsGpuSource() });
}

/// <summary>
/// What the kernel drivers publish: amdgpu (load, memory, temperatures, fan, power), i915 and xe (clock, how much of the time the GPU was
/// awake, temperature on their own cards), nouveau and anything else with a hwmon sensor.
/// </summary>
internal sealed class SysfsGpuSource : IGpuSource
{
    readonly GpuPower _power = new();
    (int card, long idle, long at) _sleep = (-1, 0, 0);
    public Func<long> Ticks = () => Environment.TickCount64;
    internal GpuPower Power => _power;

    public string Label => "sysfs";
    public bool Authoritative => false;
    public string Status { get; private set; } = "not used yet";
    public bool Applies(GpuAdapter? adapter) => adapter is { Luid: > 0 };

    public GpuPartial? Read(GpuAdapter? adapter)
    {
        if (adapter is not { Luid: > 0 } || DrmCards.Get((int)adapter.Luid - 1) is not { } card) { Status = "no matching hardware"; return null; }
        // NVML reads the NVIDIA driver; asking again here would only touch a sleeping card
        var label = card.Driver.Length > 0 ? card.Driver : "sysfs";
        var p = _power.Read(card, label, adapter.Name, () => ReadCard(card, adapter, label), () => { });
        Status = p == null ? "no reading" : "ok";
        return p;
    }

    GpuPartial ReadCard(DrmCard card, GpuAdapter adapter, string label)
    {
        var p = new GpuPartial { Source = label };
        var hwmon = DrmCards.Hwmon(card);
        switch (card.Driver)
        {
            case "amdgpu":
                if (Host.ReadLong(card.Device + "/gpu_busy_percent") is long busy and >= 0 and <= 100) p.Load = busy;
                p.VramTotal = Host.ReadLong(card.Device + "/mem_info_vram_total");
                p.VramUsed = Host.ReadLong(card.Device + "/mem_info_vram_used");
                break;
            case "i915":
                p.Load = Awake(card, card.Dir + "/gt/gt0/rc6_residency_ms", card.Dir + "/power/rc6_residency_ms");
                p.ClockMhz = (int?)Host.ReadLong(card.Dir + "/gt_cur_freq_mhz");
                break;
            case "xe":
                p.Load = Awake(card, card.Device + "/tile0/gt0/gtidle/idle_residency_ms");
                p.ClockMhz = (int?)Host.ReadLong(card.Device + "/tile0/gt0/freq0/cur_freq");
                break;
        }
        if (hwmon != null) Sensors(hwmon, p);
        if (p.TempC == null)
            p.Note = card.Driver switch
            {
                "nvidia" => "Temperature needs the NVIDIA management library (libnvidia-ml), which comes with the driver.",
                "i915" or "xe" when adapter.Integrated => "Graphics built into the processor has no sensor of its own; the CPU temperature covers it.",
                "" => "This graphics device reports no temperature.",
                var d => $"The {d} driver reports no temperature for this card."
            };
        return p;
    }

    /// <summary>Intel has no load figure in sysfs, but counts the time the GPU slept: the rest is the time it was awake.</summary>
    double? Awake(DrmCard card, params string[] files)
    {
        long? idle = files.Select(Host.ReadLong).FirstOrDefault(v => v != null);
        long now = Ticks();
        var (c, before, at) = _sleep;
        if (idle == null) return null;
        _sleep = (card.Index, idle.Value, now);
        if (c != card.Index || now - at < 200 || idle.Value < before) return null;
        return Math.Clamp(100.0 * (1 - (double)(idle.Value - before) / (now - at)), 0, 100);
    }

    static void Sensors(string hwmon, GpuPartial p)
    {
        var temps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Host.Files(hwmon))
        {
            if (!f.StartsWith("temp") || !f.EndsWith("_input") || !int.TryParse(f[4..^6], out int n)) continue;
            if (Host.ReadLong($"{hwmon}/{f}") is not long m || m <= 0 || m > 150_000) continue;
            temps.TryAdd(Host.Read1($"{hwmon}/temp{n}_label") ?? $"temp{n}", m / 1000.0);
        }
        // amdgpu: edge, junction, mem. xe: pkg, vram. i915 and nouveau: temp1
        var main = new[] { "edge", "pkg", "temp1" }.FirstOrDefault(temps.ContainsKey) ?? temps.Keys.FirstOrDefault(k => k is not ("junction" or "mem" or "vram"));
        if (main != null) { p.TempC = temps[main]; p.TempSensor = main; }
        if (temps.TryGetValue("junction", out var hot)) { p.HotSpotC = hot; if (p.TempC == null) { p.TempC = hot; p.TempSensor = "junction"; } }

        if ((Host.ReadLong(hwmon + "/power1_average") ?? Host.ReadLong(hwmon + "/power1_input")) is long uw && uw >= 0) p.PowerW = uw / 1_000_000.0;
        if (Host.ReadLong(hwmon + "/fan1_input") is long rpm && rpm >= 0) p.FanRpm = (int)rpm;
        if (Host.ReadLong(hwmon + "/pwm1") is long pwm && pwm >= 0)
        {
            long max = Host.ReadLong(hwmon + "/pwm1_max") is long x and > 0 ? x : 255;
            p.FanPct = (int)Math.Round(Math.Min(100.0, 100.0 * pwm / max));
        }
        if (p.ClockMhz == null && Host.ReadLong(hwmon + "/freq1_input") is long hz && hz > 0) p.ClockMhz = (int)(hz / 1_000_000);
    }
}
