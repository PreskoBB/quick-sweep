using QuickSweep.Core;
using Xunit;

namespace QuickSweep.Linux.Tests.SystemParts;

/// <summary>
/// Attribute names, units and pretty values as libatasmart makes them (atasmart.c: milliseconds, millikelvin, sectors, MB) and UDisks2
/// passes them on (org.freedesktop.UDisks2.Drive.Ata.SmartGetAttributes); NVMe keys from org.freedesktop.UDisks2.NVMe.Controller.
/// </summary>
[Collection("system")]
public class HealthTests : IDisposable
{
    readonly Fixture _f = new();
    public void Dispose() => _f.Dispose();

    static AtaAttribute A(byte id, string name, int value, long pretty, int unit, int threshold = 0) => new(id, name, value, value, threshold, pretty, unit);

    static UDisksDrive Ata(params AtaAttribute[] attributes) => new()
    {
        Path = "/org/freedesktop/UDisks2/drives/Sample", Model = "Sample SSD 860", Serial = "S3Z9", Revision = "1B6Q", Size = 500_000_000_000, RotationRate = 0, Disks = { "sda" },
        Ata = new() { Supported = true, Enabled = true, Updated = 1, TemperatureK = 307.15, PowerOnSeconds = 3600 * 10, Attributes = attributes.ToList() }
    };

    static DriveReport Judge(UDisksDrive d)
    {
        var r = DriveHealth.Describe(d, 0, new());
        DriveHealth.Fill(r, d);
        return r;
    }

    [Fact]
    public void AtaAttributesInTheDrivesOwnUnits()
    {
        var r = Judge(Ata(
            A(5, "reallocated-sector-count", 100, 8, 3, 10), A(9, "power-on-hours", 99, 4180L * 3_600_000, 2), A(177, "wear-leveling-count", 93, 61, 1),
            A(194, "temperature-celsius-2", 66, 34 * 1000 + 273150, 4), A(197, "current-pending-sector", 100, 0, 3), A(199, "udma-crc-error-count", 100, 2, 1),
            A(241, "total-lbas-written", 99, 1_000_000L * 65536 * 512 / 1_000_000, 7), A(230, "head-amplitude", 100, 12345, 0), A(250, "attribute-250", 100, 7, 1)));
        Assert.Null(r.Error);
        Assert.Equal(("Sample SSD 860", "SATA", true, "ATA SMART (UDisks2)"), (r.Model, r.Bus, r.IsSsd, r.Method));
        Assert.Equal((34.0, 4180L, 8L, 0L, 2L, 93.0), (r.TempC!.Value, r.PowerOnHours!.Value, r.Reallocated!.Value, r.Pending!.Value, r.CrcErrors!.Value, r.LifeLeftPct!.Value));
        Assert.Equal(1_000_000, r.Attrs.Single(a => a.Id == 241).Raw);
        Assert.Equal(0, r.Attrs.Single(a => a.Id == 230).Raw);                 // a value without a unit means nothing
        Assert.Equal("Reallocated sectors", r.Attrs.Single(a => a.Id == 5).Name);
        Assert.Equal("attribute-250", r.Attrs.Single(a => a.Id == 250).Name);
        Assert.Equal(HealthState.Warning, r.State);                             // 8 reallocated sectors, seen for the first time
    }

    [Fact]
    public void ADriveThatSaysItIsFailing()
    {
        var d = Ata(A(5, "reallocated-sector-count", 100, 0, 3, 10));
        d.Ata!.Failing = true;
        var r = Judge(d);
        Assert.Equal((HealthState.Critical, "is failing"), (r.State, r.Headline));
        Assert.Contains(r.Findings, f => f.Contains("self-check says it is failing"));
        Assert.Equal(34, r.TempC);                                              // no temperature attribute: the drive's own figure
    }

    static UDisksDrive Nvme(Dictionary<string, long> log, params string[] warnings) => new()
    {
        Model = "Sample NVMe 1TB", Serial = "N1", Size = 1_000_000_000_000, Disks = { "nvme0n1" },
        Nvme = new() { Updated = 1, PowerOnHours = 812, TemperatureK = 311, Warnings = warnings, Log = log }
    };

    static Dictionary<string, long> Log(long spare = 100, long used = 3, long media = 0) => new()
    {
        ["avail_spare"] = spare, ["spare_thresh"] = 10, ["percent_used"] = used, ["media_errors"] = media, ["total_data_written"] = 41_500_000_000_000,
        ["unsafe_shutdowns"] = 12, ["power_cycles"] = 300, ["num_err_log_entries"] = 0, ["wctemp"] = 354
    };

    [Fact]
    public void HealthyNvme()
    {
        var r = Judge(Nvme(Log()));
        Assert.Equal((HealthState.Good, "NVMe", true), (r.State, r.Bus, r.IsSsd));
        Assert.Equal((38.0, 97.0, 812L, 41.5), (r.TempC!.Value, r.LifeLeftPct!.Value, r.PowerOnHours!.Value, r.WrittenTb!.Value));
        Assert.Empty(r.Findings);
        Assert.NotEmpty(r.Attrs);                                              // the alerts and the baseline need the table
    }

    [Theory]
    [InlineData(100, 92, 0, "", HealthState.Critical, "SSD life left is only 8%")]
    [InlineData(100, 80, 0, "", HealthState.Warning, "SSD life left 20%")]
    [InlineData(5, 3, 0, "spare", HealthState.Critical, "Available spare (percent): value 5 reached its failure threshold 10")]
    [InlineData(0, 3, 0, "spare", HealthState.Critical, "Available spare (percent)")]
    [InlineData(100, 3, 4, "", HealthState.Critical, "4 uncorrectable read errors")]
    [InlineData(100, 3, 0, "degraded", HealthState.Critical, "internal errors have made it unreliable")]
    [InlineData(100, 3, 0, "readonly", HealthState.Critical, "switched itself to read-only")]
    [InlineData(100, 3, 0, "volatile_mem", HealthState.Critical, "protection against power loss has failed")]
    public void NvmeProblemsAreFound(long spare, long used, long media, string warning, HealthState state, string words)
    {
        var r = Judge(Nvme(Log(spare, used, media), warning.Length == 0 ? Array.Empty<string>() : new[] { warning }));
        Assert.Equal(state, r.State);
        Assert.Contains(r.Findings, f => f.Contains(words));

        // the pages judge every report again against the remembered numbers: the finding must survive that
        DriveHealth.ApplyBaseline(new() { r }, new BaselineStore(), DateTime.Now);
        Assert.Equal(state, r.State);
        Assert.Contains(r.Findings, f => f.Contains(words));
    }

    [Fact]
    public void MediaErrorsThatGrowAreGettingWorse()
    {
        var store = new BaselineStore();
        DriveHealth.ApplyBaseline(new() { Judge(Nvme(Log(media: 1))) }, store, DateTime.Now.AddDays(-3));
        var later = Judge(Nvme(Log(media: 9)));
        DriveHealth.ApplyBaseline(new() { later }, store, DateTime.Now);
        Assert.True(later.Degrading);
        Assert.Equal("is getting worse", later.Headline);
    }

    [Fact]
    public void WhatCannotBeReadSaysWhy()
    {
        var usb = new UDisksDrive { ConnectionBus = "usb", Size = 1, Disks = { "sdb" }, Model = "Stick" };
        Assert.Contains("USB drive", DriveHealth.Describe(usb, 0, new()).Error);
        var virt = new UDisksDrive { Size = 1, Disks = { "vda" } };
        Assert.Contains("virtual disk", DriveHealth.Describe(virt, 0, new()).Error);
        var off = Ata(); off.Ata!.Enabled = false;
        Assert.Contains("switched off", DriveHealth.Describe(off, 0, new()).Error);
        var empty = Judge(Ata());
        Assert.Equal(("the drive gave no SMART data", HealthState.Unknown), (empty.Error, empty.State));
    }

    [Fact]
    public void MountPointsAreThoseOfTheDriveThroughLuks()
    {
        _f.Dir("/sys/class/block/dm-0/slaves/nvme0n1p3");
        var mounts = new List<Mounts.Mount> { new("/", "btrfs", "/dev/mapper/x", "dm-0"), new("/mnt/d", "ext4", "/dev/sda1", "sda1"), new("/tank", "zfs", "tank", "zfs:tank") };
        Assert.Equal(new[] { "/" }, DriveHealth.Describe(Nvme(Log()), 0, mounts).Letters);
    }

    [Fact]
    public void WithoutUDisksTheDrivesAreStillListed()
    {
        _f.File("/sys/block/nvme0n1/size", "1953525168\n").File("/sys/block/nvme0n1/device/model", "Sample NVMe 1TB              \n").File("/sys/block/nvme0n1/queue/rotational", "0\n");
        _f.File("/sys/block/sda/size", "3907029168\n").File("/sys/block/sda/queue/rotational", "1\n").File("/sys/block/zram0/size", "100\n").File("/sys/block/loop0/size", "100\n").File("/sys/block/sr0/size", "100\n");
        DriveHealth.BusAddress = "unix:path=" + _f.Real("/no/such/bus");
        try
        {
            var list = DriveHealth.ReadAll(includeHdd: true);
            Assert.Equal(new[] { "Sample NVMe 1TB", "Drive sda" }, list.Select(d => d.Model));
            Assert.All(list, d => Assert.Contains("udisks2", d.Error));
            Assert.Equal(1953525168L * 512, list[0].SizeBytes);
            Assert.False(list[1].IsSsd);
        }
        finally { DriveHealth.BusAddress = null; }
    }
}
