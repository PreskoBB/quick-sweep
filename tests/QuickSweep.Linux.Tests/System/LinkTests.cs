using QuickSweep.Core;
using Xunit;

namespace QuickSweep.Linux.Tests.SystemParts;

public sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute() { if (!OperatingSystem.IsLinux()) Skip = "needs real symbolic links (Linux)"; }
}

/// <summary>
/// On a real system the entries of /sys/class/hwmon, drm, block and thermal are symbolic links into /sys/devices, and /dev/mapper and
/// /dev/disk/by-label are links too. The other fixtures use plain folders, so this one builds the real shape.
/// </summary>
[Collection("system")]
public class LinkTests : IDisposable
{
    readonly Fixture _f = new();
    public void Dispose() => _f.Dispose();

    void DirLink(string path, string target)
    {
        _f.Dir(Path.GetDirectoryName(path)!.Replace('\\', '/'));
        Directory.CreateSymbolicLink(_f.Real(path), target);
    }

    [LinuxFact]
    public void SensorsCardsAndDisksAreFoundThroughLinks()
    {
        const string pci = "/sys/devices/pci0000:00/0000:00:08.1/0000:0a:00.0";
        _f.File("/proc/cpuinfo", "vendor_id\t: AuthenticAMD\nmodel name\t: AMD Ryzen 7 7700X 8-Core Processor\n");
        _f.File("/sys/devices/pci0000:00/0000:00:18.3/hwmon/hwmon2/name", "k10temp\n").File("/sys/devices/pci0000:00/0000:00:18.3/hwmon/hwmon2/temp1_input", "41000\n");
        DirLink("/sys/class/hwmon/hwmon2", "../../devices/pci0000:00/0000:00:18.3/hwmon/hwmon2");

        _f.File(pci + "/uevent", "DRIVER=amdgpu\nPCI_ID=1002:73BF\nPCI_SLOT_NAME=0000:0a:00.0\n").File(pci + "/boot_vga", "1\n").File(pci + "/gpu_busy_percent", "12\n");
        _f.File(pci + "/hwmon/hwmon3/name", "amdgpu\n").File(pci + "/hwmon/hwmon3/temp1_input", "49000\n").File(pci + "/hwmon/hwmon3/temp1_label", "edge\n");
        _f.Dir(pci + "/drm/card0");
        DirLink(pci + "/drm/card0/device", "../..");
        DirLink("/sys/class/drm/card0", "../../devices/pci0000:00/0000:00:08.1/0000:0a:00.0/drm/card0");

        _f.File("/sys/devices/virtual/block/dm-0/removable", "0\n").Dir("/sys/devices/virtual/block/dm-0/slaves");
        DirLink("/sys/class/block/dm-0", "../../devices/virtual/block/dm-0");
        _f.Dir("/sys/devices/block/sda");
        DirLink("/sys/devices/virtual/block/dm-0/slaves/sda2", "../../../../block/sda");
        _f.File("/dev/dm-0", "").Dir("/dev/mapper").Dir("/dev/disk/by-label");
        File.CreateSymbolicLink(_f.Real("/dev/mapper/root"), "../dm-0");
        File.CreateSymbolicLink(_f.Real("/dev/disk/by-label/fedora"), "../../dm-0");
        _f.File("/proc/self/mountinfo", "60 1 0:33 / / rw - ext4 /dev/mapper/root rw\n");
        _f.Disks["/"] = (100, 50);

        var cpu = new CpuSensor(); cpu.Open();
        Assert.Equal(41, cpu.TempC);
        var card = Assert.Single(DrmCards.List());
        Assert.Equal(("amdgpu", "0000:0a:00.0"), (card.Driver, card.Slot));
        var gpu = new GpuMonitor(new LinuxGpuLister(), new IGpuSource[] { new SysfsGpuSource() }).Read()!;
        Assert.Equal((49.0, 12.0), (gpu.TempC!.Value, gpu.Load!.Value));
        Assert.Equal("fedora", Assert.Single(SystemStats.ReadDrives(0)).Label);
        Assert.Equal(new[] { "sda" }, Mounts.Disks("dm-0"));
    }
}
