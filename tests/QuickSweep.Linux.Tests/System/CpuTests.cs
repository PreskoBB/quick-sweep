using QuickSweep.Core;
using Xunit;

namespace QuickSweep.Linux.Tests.SystemParts;

/// <summary>
/// Sensor names and layouts are the kernel's: Documentation/hwmon/k10temp.rst ("Tctl", "Tdie" as temp2, "Tccd1"), coretemp.rst
/// ("Package id Y", "Core N"), github.com/ocerman/zenpower zenpower.c ("Tdie", "Tctl", "SVI2_P_Core", "SVI2_P_SoC", microwatts),
/// Documentation/driver-api/thermal (thermal_zone type "x86_pkg_temp"; "cpu-thermal" on Raspberry Pi, whose hwmon is "cpu_thermal").
/// </summary>
[Collection("system")]
public class CpuTests : IDisposable
{
    readonly Fixture _f = new();
    public void Dispose() => _f.Dispose();

    void Chip(int n, string name, params (int index, string? label, long value)[] temps)
    {
        var dir = "/sys/class/hwmon/hwmon" + n;
        _f.File(dir + "/name", name + "\n");
        foreach (var (i, label, value) in temps)
        {
            _f.File($"{dir}/temp{i}_input", value + "\n");
            if (label != null) _f.File($"{dir}/temp{i}_label", label + "\n");
        }
    }

    void CpuInfo(string vendor, string model, double mhz = 2200.5)
        => _f.File("/proc/cpuinfo", $"processor\t: 0\nvendor_id\t: {vendor}\ncpu family\t: 25\nmodel\t\t: 33\nmodel name\t: {model}\ncpu MHz\t\t: {mhz.ToString(System.Globalization.CultureInfo.InvariantCulture)}\n\n");

    CpuSensor Read()
    {
        var s = new CpuSensor();
        s.Open();
        return s;
    }

    /// <summary>An AMD desktop: k10temp next to the NVMe drive's and the graphics card's own chips.</summary>
    [Fact]
    public void AmdDesktopPrefersTdieAndIgnoresOtherChips()
    {
        CpuInfo("AuthenticAMD", "AMD Ryzen 7 1700X Eight-Core Processor");
        Chip(0, "nvme", (1, "Composite", 61850));
        Chip(1, "k10temp", (1, "Tctl", 68500), (2, "Tdie", 48500), (3, "Tccd1", 71000));
        Chip(2, "amdgpu", (1, "edge", 77000));
        _f.File("/sys/devices/system/cpu/cpu0/cpufreq/scaling_cur_freq", "2200000\n");
        _f.File("/sys/devices/system/cpu/cpu1/cpufreq/scaling_cur_freq", "3800000\n");
        _f.Dir("/sys/devices/system/cpu/cpuidle");

        var s = Read();
        Assert.Equal(48.5, s.TempC);
        Assert.Equal("k10temp Tdie", s.SensorName);
        Assert.Equal("AMD Ryzen 7 1700X Eight-Core Processor", s.CpuName);
        Assert.Equal(3000, s.ClockMhz);
        Assert.Equal("ok", s.Status);
        Assert.Null(s.PowerW);
    }

    [Fact]
    public void AmdWithOnlyTctlUsesIt()
    {
        CpuInfo("AuthenticAMD", "AMD Ryzen 7 5800X 8-Core Processor");
        Chip(0, "k10temp", (1, "Tctl", 52125), (3, "Tccd1", 60000));
        Assert.Equal(52.125, Read().TempC);
    }

    [Fact]
    public void ZenpowerAddsItsPowerReadings()
    {
        CpuInfo("AuthenticAMD", "AMD Ryzen 5 3600 6-Core Processor");
        Chip(3, "zenpower", (1, "Tdie", 40250), (2, "Tctl", 40250));
        _f.File("/sys/class/hwmon/hwmon3/power1_input", "22500000\n").File("/sys/class/hwmon/hwmon3/power2_input", "7500000\n");
        var s = Read();
        Assert.Equal(40.25, s.TempC);
        Assert.Equal(30, s.PowerW);
    }

    [Fact]
    public void IntelLaptopReadsThePackage()
    {
        CpuInfo("GenuineIntel", "Intel(R) Core(TM) i5-8250U CPU @ 1.60GHz");
        Chip(0, "acpitz", (1, null, 27800));
        Chip(1, "coretemp", (1, "Package id 0", 45000), (2, "Core 0", 47000), (3, "Core 1", 44000));
        var s = Read();
        Assert.Equal(45, s.TempC);
        Assert.Equal("coretemp Package id 0", s.SensorName);
    }

    [Fact]
    public void TwoSocketsShowTheHotter()
    {
        CpuInfo("GenuineIntel", "Intel(R) Xeon(R) CPU E5-2680 v4 @ 2.40GHz");
        Chip(0, "coretemp", (1, "Package id 0", 41000));
        Chip(1, "coretemp", (1, "Package id 1", 55000));
        Assert.Equal(55, Read().TempC);
    }

    [Fact]
    public void RaspberryPiAndThermalZones()
    {
        _f.File("/proc/cpuinfo", "processor\t: 0\nBogoMIPS\t: 108.00\n\nHardware\t: BCM2835\nModel\t\t: Raspberry Pi 4 Model B Rev 1.4\n");
        Chip(0, "cpu_thermal", (1, null, 39433));
        var s = Read();
        Assert.Equal(39.433, s.TempC);
        Assert.Equal("Raspberry Pi 4 Model B Rev 1.4", s.CpuName);
    }

    [Fact]
    public void ThermalZoneWhenThereIsNoChip()
    {
        CpuInfo("GenuineIntel", "Intel(R) Atom(TM) x5-Z8350");
        _f.File("/sys/class/thermal/thermal_zone0/type", "acpitz\n").File("/sys/class/thermal/thermal_zone0/temp", "20000\n");
        _f.File("/sys/class/thermal/thermal_zone1/type", "x86_pkg_temp\n").File("/sys/class/thermal/thermal_zone1/temp", "51000\n");
        _f.File("/sys/class/thermal/cooling_device0/type", "Processor\n");
        var s = Read();
        Assert.Equal(51, s.TempC);
        Assert.Equal("thermal zone x86_pkg_temp", s.SensorName);
    }

    [Fact]
    public void LaptopBoardChipLabelledCpu()
    {
        CpuInfo("GenuineIntel", "Intel(R) Core(TM) i7-8650U CPU @ 1.90GHz");
        Chip(0, "dell_smm", (1, "CPU", 45000), (2, "Ambient", 33000));
        Assert.Equal(45, Read().TempC);
    }

    [Fact]
    public void VirtualMachineSaysThereIsNoSensor()
    {
        CpuInfo("GenuineIntel", "Intel(R) Xeon(R) Processor", 2095.078);
        var s = Read();
        Assert.Null(s.TempC);
        Assert.Contains("virtual machine", s.Status);
        Assert.Equal(2095.078, s.ClockMhz!.Value, 3);          // from cpuinfo when there is no cpufreq
    }

    [Fact]
    public void MissingDriverIsNamed()
    {
        CpuInfo("AuthenticAMD", "AMD Ryzen 9 7950X");
        Chip(0, "nvme", (1, "Composite", 35000));
        Assert.Contains("modprobe k10temp", Read().Status);
    }

    [Fact]
    public void RenumberedChipIsFoundAgain()
    {
        CpuInfo("AuthenticAMD", "AMD Ryzen 7 5800X");
        Chip(2, "k10temp", (1, "Tctl", 50000));
        var s = Read();
        Assert.Equal(50, s.TempC);
        _f.Delete("/sys/class/hwmon/hwmon2");
        Chip(5, "k10temp", (1, "Tctl", 62000));
        s.Update();
        Assert.Equal(62, s.TempC);
        _f.Delete("/sys/class/hwmon/hwmon5");
        s.Update();
        Assert.Null(s.TempC);
        Assert.NotEqual("ok", s.Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-1\n")]
    [InlineData("not a number\n")]
    public void NonsenseIsNoReading(string value)
    {
        CpuInfo("AuthenticAMD", "AMD Ryzen 7 5800X");
        _f.File("/sys/class/hwmon/hwmon0/name", "k10temp\n").File("/sys/class/hwmon/hwmon0/temp1_input", value);
        Assert.Null(Read().TempC);
    }
}
