using QuickSweep.Core;
using Xunit;

namespace QuickSweep.Linux.Tests.SystemParts;

[Collection("system")]
public class StatsTests : IDisposable
{
    readonly Fixture _f = new();
    public void Dispose() => _f.Dispose();

    const long GB = 1024L * 1024 * 1024;

    [Fact]
    public void CpuLoadFromTwoReadingsDoesNotCountGuestTwice()
    {
        var stats = new SystemStats();
        // user nice system idle iowait irq softirq steal guest guest_nice (proc(5))
        _f.File("/proc/stat", "cpu  1000 0 500 8000 500 0 0 0 900 0\ncpu0 1000 0 500 8000 500 0 0 0 900 0\nintr 1\n");
        Assert.Equal(0, stats.ReadCpuLoad());
        _f.File("/proc/stat", "cpu  1600 0 700 8900 600 100 100 0 1400 0\n");
        // total +2000 (user 600, system 200, idle 900, iowait 100, irq 100, softirq 100), idle+iowait +1000
        Assert.Equal(50, stats.ReadCpuLoad(), 6);
    }

    [Fact]
    public void MemoryAsTheContractDefinesIt()
    {
        _f.File("/proc/meminfo",
            "MemTotal:       16314444 kB\nMemFree:         1253776 kB\nMemAvailable:    9824820 kB\nBuffers:          612304 kB\nCached:          8062140 kB\n" +
            "SwapCached:         1024 kB\nZswap:             20480 kB\nZswapped:          81920 kB\nSwapTotal:       8388604 kB\nSwapFree:        7340028 kB\n" +
            "Dirty:              2048 kB\nWriteback:             0 kB\nShmem:            500000 kB\nKReclaimable:     480000 kB\nSlab:             700000 kB\n" +
            "SReclaimable:     480000 kB\nSUnreclaim:       220000 kB\nKernelStack:       24000 kB\nPageTables:        60000 kB\nHugePages_Total:       0\n");
        // captured from a real zram swap: the third number is what zram occupies in memory
        _f.File("/sys/block/zram0/mm_stat", "    4096       79    12288        0    12288        0        0        0        0\n");

        var m = new SystemStats().ReadMemory();
        Assert.Equal(16314444L * 1024, m.Total);
        Assert.Equal(9824820L * 1024, m.Available);
        Assert.Equal(m.Total - m.Available, m.InUse);
        Assert.Equal(1253776L * 1024, m.Free);
        Assert.Equal(2048L * 1024, m.Modified);
        Assert.Equal((8062140L + 612304 + 480000 - 500000 - 2048) * 1024, m.Standby);
        Assert.Equal((220000L + 60000 + 24000) * 1024, m.KernelNonpaged);
        Assert.Equal(0, m.KernelPaged);
        Assert.Equal((16314444L + 8388604) * 1024, m.CommitLimit);
        Assert.Equal(m.InUse + (8388604L - 7340028) * 1024, m.Commit);
        Assert.Equal(20480L * 1024 + 12288, m.Compressed);
        Assert.True(m.ListsKnown);
        var same = new SystemStats(); same.SetCompressed(999); Assert.Equal(m.Compressed, same.ReadMemory().Compressed);
    }

    [Fact]
    public void NothingReadableIsAllZero()
    {
        var m = new SystemStats().ReadMemory();
        Assert.Equal(0, m.Total);
        Assert.Equal(0, new SystemStats().ReadCpuLoad());
        Assert.Empty(SystemStats.ReadDrives(10));
        Assert.Equal(TimeSpan.Zero, SystemStats.Uptime());
    }

    [Fact]
    public void Uptime()
    {
        _f.File("/proc/uptime", "350735.47 234388.90\n");
        Assert.Equal(350735.47, SystemStats.Uptime().TotalSeconds, 2);
    }

    /// <summary>
    /// The default Fedora Workstation layout (btrfs subvolumes "root" and "home", ext4 /boot, FAT /boot/efi) with the noise a desktop has.
    /// The btrfs lines follow what a real kernel writes (captured: both subvolumes and a bind mount share one device number and one source).
    /// </summary>
    const string FedoraMounts =
        "22 60 0:21 / /proc rw,nosuid,nodev,noexec,relatime shared:12 - proc proc rw\n" +
        "60 1 0:33 /root / rw,relatime shared:1 - btrfs /dev/nvme0n1p3 rw,seclabel,compress=zstd:1,ssd,space_cache=v2,subvolid=256,subvol=/root\n" +
        "31 60 0:25 / /tmp rw,nosuid,nodev shared:13 - tmpfs tmpfs rw,seclabel\n" +
        "74 60 0:33 /home /home rw,relatime shared:28 - btrfs /dev/nvme0n1p3 rw,seclabel,compress=zstd:1,ssd,space_cache=v2,subvolid=257,subvol=/home\n" +
        "75 60 259:2 / /boot rw,relatime shared:30 - ext4 /dev/nvme0n1p2 rw,seclabel\n" +
        "81 75 259:1 / /boot/efi rw,relatime shared:32 - vfat /dev/nvme0n1p1 rw,fmask=0077,dmask=0077\n" +
        "90 60 8:1 / /mnt/My\\040Games rw,relatime shared:40 - ext4 /dev/sda1 rw\n" +
        "91 60 8:1 / /var/lib/flatpak/bind rw,relatime shared:40 - ext4 /dev/sda1 rw\n" +
        "92 60 7:0 / /var/lib/snapd/snap/core22/1122 ro,nodev,relatime shared:41 - squashfs /dev/loop0 ro\n" +
        "93 60 0:44 / /var/lib/docker/overlay2/abc/merged rw,relatime - overlay overlay rw,lowerdir=/x\n" +
        "94 60 0:45 / /home/ann/nas rw,relatime - nfs4 nas:/srv rw\n" +
        "95 60 0:46 / /mnt/share rw,relatime - cifs //nas/share rw\n" +
        "96 60 0:47 / /home/ann/remote rw,relatime - fuse.sshfs ann@host: rw\n" +
        "97 60 8:17 / /run/media/ann/STICK rw,nosuid,nodev,relatime - vfat /dev/sdb1 rw\n" +
        "98 60 8:33 / /run/media/ann/Archive rw,relatime - fuseblk /dev/sdc1 rw\n" +
        "99 60 0:50 / /tank rw,relatime - zfs tank rw\n" +
        "100 60 0:51 / /tank/media rw,relatime - zfs tank/media rw\n";

    void Fedora()
    {
        _f.File("/proc/self/mountinfo", FedoraMounts);
        _f.File("/sys/class/block/sda/removable", "0\n").File("/sys/class/block/sdb/removable", "1\n").File("/sys/class/block/sdc/removable", "0\n");
        _f.Link("/dev/disk/by-label/fedora", "../../nvme0n1p3").Link("/dev/disk/by-label/Games", "../../sda1");
        _f.Disks["/"] = (476 * GB, 268 * GB);
        _f.Disks["/home"] = (476 * GB, 268 * GB);
        _f.Disks["/mnt/My Games"] = (931 * GB, 8 * GB);
        _f.Disks["/run/media/ann/Archive"] = (1863 * GB, 100 * GB);
        _f.Disks["/run/media/ann/STICK"] = (16 * GB, 1 * GB);
        _f.Disks["/tank"] = (3000 * GB, 2000 * GB);
        _f.Disks["/tank/media"] = (2500 * GB, 2000 * GB);
        _f.Disks["/boot"] = (1 * GB, 1 * GB);
    }

    [Fact]
    public void DrivesAreLocalOnesOncePerDevice()
    {
        Fedora();
        var drives = SystemStats.ReadDrives(10);
        Assert.Equal(new[] { "/", "/mnt/My Games", "/run/media/ann/Archive", "/tank" }, drives.Select(d => d.Letter));
        Assert.Equal("fedora", drives[0].Label);
        Assert.Equal("Games", drives[1].Label);
        Assert.False(drives[0].Low);
        Assert.True(drives[1].Low);
        Assert.Equal(268 * GB, drives[0].Free);
    }

    /// <summary>Captured in WSL: btrfs on LVM on LUKS; dm-1 (the volume) sits on dm-0 (LUKS), which sits on the partition.</summary>
    [Fact]
    public void LuksAndLvmAreFollowedToTheDisk()
    {
        _f.File("/proc/self/mountinfo",
            "400 60 0:73 /root / rw,relatime - btrfs /dev/mapper/qsvg-root rw,compress=zstd:1,space_cache=v2,subvolid=256,subvol=/root\n" +
            "401 400 0:73 /home /home rw,relatime - btrfs /dev/mapper/qsvg-root rw,compress=zstd:1,space_cache=v2,subvolid=257,subvol=/home\n" +
            "402 60 0:73 /home /srv/bind rw,relatime - btrfs /dev/mapper/qsvg-root rw,compress=zstd:1,space_cache=v2,subvolid=257,subvol=/home\n");
        _f.Link("/dev/mapper/qs-luks", "../dm-0").Link("/dev/mapper/qsvg-root", "../dm-1").Link("/dev/disk/by-label/fedora", "../../dm-1");
        _f.Dir("/sys/class/block/dm-1/slaves/dm-0").Dir("/sys/class/block/dm-0/slaves/nvme0n1p3");
        _f.File("/sys/class/block/dm-1/removable", "0\n");
        _f.Disks["/"] = (713031680, 623902720);

        var d = Assert.Single(SystemStats.ReadDrives(0));
        Assert.Equal("/", d.Letter);
        Assert.Equal("fedora", d.Label);
        Assert.Equal(new[] { "nvme0n1" }, Mounts.Disks("dm-1"));
    }

    /// <summary>udev writes what a file name cannot hold as \x20 (tested apart: Windows cannot make such a file name).</summary>
    [Fact]
    public void LabelsAreUnescaped()
    {
        Assert.Equal("My Games", Mounts.UdevUnescape("My\\x20Games"));
        Assert.Equal("Παιχνίδια 2", Mounts.UdevUnescape("Παιχνίδια\\x202"));
    }

    [Theory]
    [InlineData("sda3", "sda")]
    [InlineData("nvme0n1p2", "nvme0n1")]
    [InlineData("nvme0n1", "nvme0n1")]
    [InlineData("mmcblk0p1", "mmcblk0")]
    [InlineData("md0p1", "md0")]
    [InlineData("vda1", "vda")]
    [InlineData("xvdb2", "xvdb")]
    [InlineData("dm-3", "dm-3")]
    public void PartitionToDisk(string part, string disk) => Assert.Equal(disk, Mounts.WholeDisk(part));
}
