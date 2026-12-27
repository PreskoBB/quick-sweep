using Tmds.DBus.Protocol;

namespace QuickSweep.Core;

/// <summary>
/// SMART and NVMe health through UDisks2 on the system bus: no root needed. The numbers are mapped onto the same report the Windows app
/// uses, so the same rules judge them (see DriveJudge.cs). A drive without data is listed with the reason.
/// </summary>
public static unsafe partial class DriveHealth
{
    /// <summary>Another bus than the system one (tests).</summary>
    internal static string? BusAddress;

    public static List<DriveReport> ReadAll(bool includeHdd, Func<DriveReport, bool>? skip = null)
    {
        if (Demo.On) return Demo.Health();
        var mounts = Mounts.Drives();
        try
        {
            using var bus = UDisksClient.Connect(BusAddress);
            var list = new List<DriveReport>();
            var drives = bus.Drives().Where(d => !d.Optical && d.Size > 0)
                .OrderBy(d => d.Disks.FirstOrDefault() ?? "~", StringComparer.Ordinal).ThenBy(d => d.Path, StringComparer.Ordinal).ToList();
            for (int n = 0; n < drives.Count; n++)
            {
                var d = drives[n];
                var r = Describe(d, n, mounts);
                list.Add(r);
                if (r.Error != null) continue;
                if (!r.IsSsd && !includeHdd || skip?.Invoke(r) == true) { r.Error = "skipped (hard disk: checked when you open this page)"; continue; }
                try { bus.ReadSmart(d); Fill(r, d); }
                catch (Exception e) { r.Error = Reason(e); }
            }
            return list;
        }
        catch (Exception e)
        {
            var why = Reason(e);
            Log.Write("drive health: " + e.Message);
            var list = FromSys(mounts);
            foreach (var r in list) r.Error = why;
            if (list.Count == 0) list.Add(new DriveReport { Model = "Drives", Error = why });
            return list;
        }
    }

    /// <summary>What can be said about a drive before its health is read; Error is set when there will be none.</summary>
    internal static DriveReport Describe(UDisksDrive d, int number, List<Mounts.Mount> mounts)
    {
        var r = new DriveReport
        {
            Number = number, Model = d.Model.Length > 0 ? d.Model : "Drive " + (d.Disks.FirstOrDefault() ?? number.ToString()),
            Serial = d.Serial, Firmware = d.Revision, SizeBytes = d.Size,
            IsSsd = d.Nvme != null || d.RotationRate == 0,
            Bus = d.Nvme != null ? "NVMe" : d.ConnectionBus == "usb" ? "USB" : d.ConnectionBus == "sdio" ? "SD" : d.Ata != null ? "SATA" : "",
            Letters = MountedOn(d.Disks, mounts),
            Method = d.Nvme != null ? "NVMe health (UDisks2)" : "ATA SMART (UDisks2)"
        };
        if (d.Ata == null && d.Nvme == null)
            r.Error = d.ConnectionBus == "usb" ? "USB drive: it does not pass health data through"
                : d.Disks.Any(n => n.StartsWith("vd") || n.StartsWith("xvd")) ? "virtual disk: it has no health data"
                : "this drive reports no health data";
        else if (d.Ata is { Supported: false }) r.Error = "this drive has no SMART";
        else if (d.Ata is { Enabled: false }) r.Error = "SMART is switched off on this drive";
        return r;
    }

    static List<string> MountedOn(List<string> disks, List<Mounts.Mount> mounts)
        => mounts.Where(m => !m.Device.StartsWith("zfs:") && Mounts.Disks(m.Device).Any(disks.Contains)).Select(m => m.Point).ToList();

    /// <summary>The numbers into the report, then the shared judgement.</summary>
    internal static void Fill(DriveReport r, UDisksDrive d)
    {
        if (d.Ata is { } ata) FillAta(r, ata);
        else if (d.Nvme is { } nvme) FillNvme(r, nvme);
        if (r.Error == null) Evaluate(r);
    }

    static void FillAta(DriveReport r, AtaHealth ata)
    {
        foreach (var a in ata.Attributes)
        {
            long raw = a.Unit switch
            {
                0 => 0,                                                                   // UDisks: the number means nothing then
                2 => a.Id is 9 or 222 or 240 ? a.Pretty / 3_600_000 : a.Pretty,           // milliseconds, shown in hours as the drive counts them
                4 => (long)Math.Round((a.Pretty - 273150) / 1000.0),                      // millikelvin -> °C
                7 => (long)Math.Round(a.Pretty * 1_000_000.0 / (65536 * 512)),            // libatasmart's MB -> the drive's own count
                _ => a.Pretty
            };
            var name = AttrName(a.Id);
            r.Attrs.Add(new SmartAttr
            {
                Id = a.Id, Name = name.StartsWith("Attribute ") ? a.Name : name, Raw = raw,
                Value = Math.Max(0, a.Value), Worst = Math.Max(0, a.Worst), Threshold = Math.Max(0, a.Threshold)
            });
        }
        if (r.Attrs.Count == 0) { r.Error = "the drive gave no SMART data"; return; }
        Summarize(r);
        if (r.TempC == null && ata.TemperatureK > 0) r.TempC = Math.Round(ata.TemperatureK - 273.15);
        if (r.PowerOnHours == null && ata.PowerOnSeconds > 0) r.PowerOnHours = (long)(ata.PowerOnSeconds / 3600);
        // the drive's own verdict, when no single number shows it
        if (ata.Failing && !r.Attrs.Any(a => a.Threshold > 0 && a.Value > 0 && a.Value <= a.Threshold))
            r.Attrs.Add(Warning(1100, "The drive's own self-check says it is failing"));
    }

    static void FillNvme(DriveReport r, NvmeHealth n)
    {
        long? Get(string key) => n.Log.TryGetValue(key, out var v) ? v : null;
        if (n.Log.Count == 0 && n.Updated == 0) { r.Error = "the drive gave no health data"; return; }

        if (n.TemperatureK > 0) r.TempC = n.TemperatureK - 273;
        if (n.PowerOnHours > 0) r.PowerOnHours = (long)n.PowerOnHours;
        if (Get("percent_used") is long used) { r.LifeLeftPct = Math.Max(0, 100 - used); r.LifeSource = "the drive's own wear estimate (percentage used)"; }
        if (Get("media_errors") is long media) r.Uncorrectable = media;
        if (Get("total_data_written") is long written && written > 0) r.WrittenTb = Math.Round(written / 1e12, 1);

        void Row(int id, string name, long? value, int threshold = 0)
        {
            if (value is long v) r.Attrs.Add(new SmartAttr { Id = id, Name = name, Raw = v, Value = (int)Math.Clamp(v, 0, int.MaxValue), Worst = (int)Math.Clamp(v, 0, int.MaxValue), Threshold = threshold });
        }
        long? spare = Get("avail_spare"), needed = Get("spare_thresh");
        bool spareLow = spare < needed;
        if (spare is long s)
            // 0 means "no value" to the judge, and no spare at all is the worst case
            r.Attrs.Add(new SmartAttr { Id = 1001, Name = "Available spare (percent)", Raw = s, Value = (int)(spareLow ? Math.Max(1, s) : s), Worst = (int)s, Threshold = spareLow ? (int)needed!.Value : 0 });
        Row(1002, "Percentage of rated life used", Get("percent_used"));
        Row(1003, "Media and data integrity errors", Get("media_errors"));
        Row(1004, "Temperature (°C)", r.TempC is double t ? (long)t : null);
        Row(1005, "Unsafe shutdowns", Get("unsafe_shutdowns"));
        Row(1006, "Power cycles", Get("power_cycles"));
        Row(1007, "Error log entries", Get("num_err_log_entries"));

        foreach (var warning in n.Warnings)
            switch (warning)
            {
                case "spare": if (!spareLow) r.Attrs.Add(Warning(1010, "The drive says its spare area is running out")); break;
                case "degraded": r.Attrs.Add(Warning(1011, "The drive says internal errors have made it unreliable")); break;
                case "readonly": r.Attrs.Add(Warning(1012, "The drive has switched itself to read-only: back up now")); break;
                case "volatile_mem": r.Attrs.Add(Warning(1013, "The drive says its protection against power loss has failed")); break;
                case "pmr_readonly": r.Attrs.Add(Warning(1014, "The drive says part of its memory became read-only")); break;
                // "temperature": the temperature itself is judged
            }
        if (r.Attrs.Count == 0) r.Error = "the drive gave no health data";
    }

    /// <summary>A verdict of the drive itself as a table row that has reached its threshold, so the judge reports it (and alerts).</summary>
    static SmartAttr Warning(int id, string text) => new() { Id = id, Name = text, Value = 1, Worst = 1, Threshold = 1, Raw = 1 };

    static string Reason(Exception e)
    {
        var name = (e as DBusErrorReplyException)?.ErrorName ?? "";
        if (name.Contains("ServiceUnknown") || name.Contains("NameHasNoOwner") || e is DBusConnectFailedException or System.Net.Sockets.SocketException)
            return "UDisks2 is not running: install the udisks2 package to see drive health";
        if (name.Contains("NotAuthorized")) return "reading it needs a password on this computer";
        if (e is TimeoutException) return "UDisks2 did not answer";
        var message = (e as DBusErrorReplyException)?.ErrorMessage ?? e.Message;
        return "health data could not be read: " + message.TrimEnd('.');
    }

    /// <summary>The drives as /sys/block lists them, for when UDisks2 cannot be asked.</summary>
    static List<DriveReport> FromSys(List<Mounts.Mount> mounts)
    {
        var list = new List<DriveReport>();
        foreach (var name in Host.Dirs("/sys/block"))
        {
            if (new[] { "loop", "ram", "zram", "dm-", "md", "sr", "fd", "nbd", "zd" }.Any(name.StartsWith)) continue;
            var dir = "/sys/block/" + name;
            long size = (Host.ReadLong(dir + "/size") ?? 0) * 512;
            if (size <= 0) continue;
            list.Add(new DriveReport
            {
                Number = list.Count, SizeBytes = size,
                Model = Host.Read1(dir + "/device/model") is { Length: > 0 } m ? m : "Drive " + name,
                Serial = Host.Read1(dir + "/device/serial") ?? "",
                IsSsd = Host.Read1(dir + "/queue/rotational") == "0",
                Bus = name.StartsWith("nvme") ? "NVMe" : name.StartsWith("mmcblk") ? "SD" : "",
                Letters = MountedOn(new() { name }, mounts)
            });
        }
        return list;
    }
}
