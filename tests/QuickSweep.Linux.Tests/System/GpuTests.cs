using QuickSweep.Core;
using Xunit;

namespace QuickSweep.Linux.Tests.SystemParts;

/// <summary>
/// sysfs names are the kernel's: amdgpu (drivers/gpu/drm/amd/pm/amdgpu_pm.c: labels "edge", "junction", "mem", power1_average in
/// microwatts, pwm1_max 255; gpu_busy_percent, mem_info_vram_*), i915 (gt/gt0/rc6_residency_ms, gt_cur_freq_mhz, hwmon temp1_input,
/// Documentation/ABI/testing/sysfs-driver-intel-i915-hwmon), xe (hwmon labels "pkg", "vram"; device/tile0/gt0/gtidle/idle_residency_ms,
/// freq0/cur_freq), nouveau hwmon temp1_input. The pci.ids lines are copied from Fedora's hwdata.
/// </summary>
[Collection("system")]
public class GpuTests : IDisposable
{
    readonly Fixture _f = new();
    public GpuTests()
    {
        _f.File("/usr/share/hwdata/pci.ids",
            "# List of PCI ID's\n1002  Advanced Micro Devices, Inc. [AMD/ATI]\n\t1638  Cezanne [Radeon Vega Series / Radeon Vega Mobile Series]\n" +
            "\t73bf  Navi 21 [Radeon RX 6800/6800 XT / 6900 XT]\n\t\t1002 0e3a  Radeon RX 6900 XT\n10de  NVIDIA Corporation\n\t1f82  TU117 [GeForce GTX 1650]\n\t1f91  TU117M [GeForce GTX 1650 Mobile / Max-Q]\n" +
            "8086  Intel Corporation\n\t3e92  CoffeeLake-S GT2 [UHD Graphics 630]\n\t56a0  DG2 [Arc A770]\nc0de  Another vendor\n\t73bf  Not this one\n");
    }
    public void Dispose() => _f.Dispose();

    const long GiB = 1L << 30;

    string Card(int n, string driver, string vendor, string device, string slot, bool bootVga = false)
    {
        var d = $"/sys/class/drm/card{n}/device";
        _f.File(d + "/uevent", $"DRIVER={driver}\nPCI_CLASS=30000\nPCI_ID={vendor}:{device}\nPCI_SUBSYS_ID=1458:400A\nPCI_SLOT_NAME={slot}\nMODALIAS=pci:x\n");
        _f.File(d + "/boot_vga", bootVga ? "1\n" : "0\n");
        _f.Dir($"/sys/class/drm/card{n}-HDMI-A-1");          // connectors are not cards
        return d;
    }

    string Hwmon(string device, string name, params (string file, string value)[] files)
    {
        var h = device + "/hwmon/hwmon4";
        _f.File(h + "/name", name + "\n");
        foreach (var (file, value) in files) _f.File(h + "/" + file, value + "\n");
        return h;
    }

    string Amd(int n, bool bootVga = true)
    {
        var d = Card(n, "amdgpu", "1002", "73BF", "0000:03:00.0", bootVga);
        _f.File(d + "/gpu_busy_percent", "37\n").File(d + "/mem_info_vram_total", "17163091968\n").File(d + "/mem_info_vram_used", "2147483648\n");
        Hwmon(d, "amdgpu", ("temp1_input", "52000"), ("temp1_label", "edge"), ("temp2_input", "66000"), ("temp2_label", "junction"), ("temp3_input", "58000"), ("temp3_label", "mem"),
            ("power1_average", "83000000"), ("fan1_input", "1200"), ("pwm1", "102"), ("pwm1_max", "255"), ("freq1_input", "2310000000"), ("freq1_label", "sclk"));
        return d;
    }

    static GpuMonitor Monitor(SysfsGpuSource? sysfs = null, NvidiaGpuSource? nvidia = null)
        => new(new LinuxGpuLister(), new IGpuSource[] { nvidia ?? new NvidiaGpuSource(new FakeNvml { Present = false }), sysfs ?? new SysfsGpuSource() });

    [Fact]
    public void AmdCardIsReadCompletely()
    {
        Amd(0);
        var mon = Monitor();
        var r = mon.Read()!;
        Assert.Equal(("AMD Radeon RX 6800/6800 XT / 6900 XT", "AMD"), (r.Name, r.Vendor));
        Assert.Equal((52.0, 66.0, 37.0), (r.TempC!.Value, r.HotSpotC!.Value, r.Load!.Value));
        Assert.Equal("edge", r.TempSensor);
        Assert.Equal((17163091968, 2147483648), (r.VramTotal, r.VramUsed));
        Assert.Equal((83.0, 1200, 40, 2310), (r.PowerW, r.FanRpm, r.FanPct, r.ClockMhz));
        Assert.Equal("amdgpu", r.TempSource);
        Assert.False(mon.Chosen!.Integrated);
    }

    [Fact]
    public void DiscreteCardBeforeTheOneInTheProcessor()
    {
        var apu = Card(0, "amdgpu", "1002", "1638", "0000:07:00.0", bootVga: true);
        _f.File(apu + "/mem_info_vram_total", "536870912\n");
        Card(1, "nvidia", "10DE", "1F91", "0000:01:00.0");
        var list = new LinuxGpuLister().List();
        Assert.Equal("AMD Radeon Vega Series / Radeon Vega Mobile Series", list[0].Name);
        Assert.True(list[0].Integrated);
        Assert.Equal("NVIDIA GeForce GTX 1650 Mobile / Max-Q", list[1].Name);
        Assert.Equal(list[1], GpuChooser.Pick(list));
    }

    [Fact]
    public void IntelLaptopShowsHowLongTheGpuWasAwake()
    {
        var d = Card(0, "i915", "8086", "3E92", "0000:00:02.0", bootVga: true);
        _f.File("/sys/class/drm/card0/gt/gt0/rc6_residency_ms", "100000\n").File("/sys/class/drm/card0/gt_cur_freq_mhz", "350\n");
        long now = 1000;
        var sysfs = new SysfsGpuSource { Ticks = () => now };
        var mon = Monitor(sysfs);
        var r = mon.Read()!;
        Assert.Equal("Intel UHD Graphics 630", r.Name);
        Assert.True(mon.Chosen!.Integrated);
        Assert.Null(r.Load);
        Assert.Null(r.TempC);
        Assert.Contains("CPU temperature", r.Note);
        Assert.Equal(350, r.ClockMhz);
        now += 4000;
        _f.File("/sys/class/drm/card0/gt/gt0/rc6_residency_ms", "103000\n");       // asleep for 3 of 4 seconds
        Assert.Equal(25, mon.Read()!.Load);
    }

    [Fact]
    public void XeCardWithItsOwnSensors()
    {
        var d = Card(0, "xe", "8086", "56A0", "0000:03:00.0", bootVga: true);
        Hwmon(d, "xe", ("temp2_input", "48000"), ("temp2_label", "pkg"), ("temp3_input", "50000"), ("temp3_label", "vram"), ("fan1_input", "900"));
        _f.File(d + "/tile0/gt0/freq0/cur_freq", "2100\n").File(d + "/tile0/gt0/gtidle/idle_residency_ms", "5\n");
        var r = Monitor().Read()!;
        Assert.Equal(("Intel Arc A770", 48.0, "pkg", 900, 2100), (r.Name, r.TempC!.Value, r.TempSensor, r.FanRpm, r.ClockMhz));
    }

    [Fact]
    public void NouveauHasItsTemperature()
    {
        var d = Card(0, "nouveau", "10DE", "1F82", "0000:01:00.0", bootVga: true);
        Hwmon(d, "nouveau", ("temp1_input", "41000"));
        var nvml = new FakeNvml();
        var r = Monitor(nvidia: new NvidiaGpuSource(nvml)).Read()!;
        Assert.Equal(("NVIDIA GeForce GTX 1650", 41.0, "nouveau"), (r.Name, r.TempC!.Value, r.TempSource));
        Assert.Null(r.Load);
        Assert.Equal(0, nvml.Reads);
    }

    sealed class FakeNvml : INvml
    {
        public bool Present { get; set; } = true;
        public int Reads, Releases;
        public double Load = 35;
        public string? Slot;
        public GpuPartial? Read(string? slot, out string why)
        {
            why = ""; Reads++; Slot = slot;
            return new GpuPartial { Source = "NVML", Name = "NVIDIA GeForce GTX 1650", TempC = 44, Load = Load, VramTotal = 4 * GiB, VramUsed = GiB };
        }
        public void Release() => Releases++;
    }

    [Fact]
    public void NvidiaDriverReadsThroughNvml()
    {
        Card(0, "nvidia", "10DE", "1F82", "0000:01:00.0", bootVga: true);
        _f.File("/proc/driver/nvidia/gpus/0000-01-00.0/information", "Model: \t\t NVIDIA GeForce GTX 1650\nIRQ:   \t\t 140\nGPU UUID: \t GPU-x\nBus Location: \t 0000:01:00.0\n");
        var nvml = new FakeNvml();
        var mon = Monitor(nvidia: new NvidiaGpuSource(nvml));
        var r = mon.Read()!;
        Assert.Equal(("NVIDIA GeForce GTX 1650", 44.0, 35.0, "NVML"), (r.Name, r.TempC!.Value, r.Load!.Value, r.TempSource));
        Assert.Equal("0000:01:00.0", nvml.Slot);
    }

    /// <summary>WSL has the NVIDIA library but no /sys/class/drm card.</summary>
    [Fact]
    public void NoCardListedButNvmlAnswers()
    {
        var r = Monitor(nvidia: new NvidiaGpuSource(new FakeNvml())).Read()!;
        Assert.Equal(44, r.TempC);
        Assert.Null(Monitor().Read());
    }

    void Laptop(string status, out string dgpu)
    {
        Card(0, "i915", "8086", "3E92", "0000:00:02.0", bootVga: true);
        dgpu = Card(1, "nvidia", "10DE", "1F91", "0000:01:00.0");
        _f.File(dgpu + "/power/control", "auto\n").File(dgpu + "/power/runtime_status", status + "\n");
    }

    [Fact]
    public void ASleepingCardIsNotTouched()
    {
        Laptop("suspended", out _);
        var nvml = new FakeNvml();
        var r = Monitor(nvidia: new NvidiaGpuSource(nvml)).Read()!;
        Assert.Equal(0, nvml.Reads);
        Assert.Null(r.TempC);
        Assert.Null(r.Load);
        Assert.Contains("asleep", r.Note);
        Assert.Equal("NVIDIA GeForce GTX 1650 Mobile / Max-Q", r.Name);
    }

    [Fact]
    public void AnIdleCardThatMaySleepIsLeftAloneForAWhile()
    {
        Laptop("active", out var dgpu);
        var nvml = new FakeNvml { Load = 0 };
        var source = new NvidiaGpuSource(nvml);
        var now = DateTime.UtcNow;
        source.Power.Clock = () => now;
        var mon = Monitor(nvidia: source);
        for (int i = 0; i < 10; i++) { Assert.Equal(44, mon.Read()!.TempC); now += TimeSpan.FromSeconds(1); }
        Assert.Equal(3, nvml.Reads);                         // then the last reading is shown
        Assert.Equal(1, nvml.Releases);
        now += GpuPower.Rest;
        mon.Read();
        Assert.Equal(4, nvml.Reads);
        _f.File(dgpu + "/power/runtime_status", "suspended\n");
        now += TimeSpan.FromSeconds(1);
        Assert.Null(mon.Read()!.TempC);
        Assert.Equal(4, nvml.Reads);
    }

    [Fact]
    public void ABusyCardIsReadEveryTime()
    {
        Laptop("active", out _);
        var nvml = new FakeNvml { Load = 60 };
        var mon = Monitor(nvidia: new NvidiaGpuSource(nvml));
        for (int i = 0; i < 6; i++) mon.Read();
        Assert.Equal(6, nvml.Reads);
    }

    [Fact]
    public void UnknownCardsAndFirmwareFramebuffers()
    {
        Card(0, "virtio_gpu", "1AF4", "1050", "0000:00:01.0", bootVga: true);
        _f.File("/sys/class/drm/card1/device/uevent", "DRIVER=simple-framebuffer\n");
        var a = Assert.Single(new LinuxGpuLister().List());
        Assert.Equal("GPU 1af4:1050", a.Name);
        var r = Monitor().Read()!;
        Assert.Contains("virtio_gpu driver reports no temperature", r.Note);
    }
}
