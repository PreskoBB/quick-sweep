using QuickSweep.Core.Cleaner;
using QuickSweep.Native;

namespace QuickSweep.Core;

/// <summary>
/// --shots --demo: every page is filled with neutral sample data instead of this PC's readings, so the README pictures show no real
/// process names, folders, drives or user names. Nothing here is read from the machine.
/// </summary>
public static class Demo
{
    public static bool On { get; set; }
    /// <summary>--demo-problem: the sample hard disk has old damage and the sample SSD a cable problem.</summary>
    public static bool Problem { get; set; }
    /// <summary>--demo-problem=worse: the remembered numbers are lower than the current ones, so the damage is growing.</summary>
    public static bool Worse { get; set; }

    const long GB = 1024L * 1024 * 1024;
    const long MB = 1024L * 1024;

    // ---- live readings --------------------------------------------------------------------------------------------
    public static Telemetry Reading() => Reading(56, 24, 49, 11);

    static Telemetry Reading(double cpuTemp, double cpuLoad, double gpuTemp, double gpuLoad)
    {
        var mem = new MemoryStats
        {
            Total = 32 * GB, InUse = (long)(9.8 * GB), Compressed = (long)(0.6 * GB), Modified = (long)(0.1 * GB),
            Standby = (long)(14.3 * GB), Free = (long)(7.4 * GB), KernelPaged = 0, KernelNonpaged = (long)(0.7 * GB),
            Commit = (long)(10.4 * GB), CommitLimit = 40 * GB, ListsKnown = true
        };
        mem.Available = mem.Total - mem.InUse;
        return new Telemetry
        {
            Time = DateTime.Now,
            CpuTemp = cpuTemp, CpuLoad = cpuLoad, CpuClock = 4350, CpuStatus = "ok",
            Gpu = new GpuReading
            {
                Name = "NVIDIA GeForce RTX 3060", Vendor = "NVIDIA", TempC = gpuTemp, Load = gpuLoad, PowerW = 34,
                VramUsed = (long)(1.7 * GB), VramTotal = 12 * GB, FanPct = 30, ClockMhz = 1320,
                TempSource = "NVML", LoadSource = "NVML", VramSource = "NVML", TempSensor = "NVML temperature"
            },
            Mem = mem,
            Drives = new[]
            {
                new DriveStat { Letter = "/", Label = "system", Total = 476 * GB, Free = 268 * GB },
                new DriveStat { Letter = "/mnt/data", Label = "data", Total = 931 * GB, Free = 695 * GB },
            },
            Uptime = TimeSpan.FromHours(54.5),
        };
    }

    /// <summary>A believable temperature history for the sparklines in the panel.</summary>
    public static IEnumerable<Telemetry> History()
    {
        var rnd = new Random(7);
        double c = 52, g = 46;
        var list = new List<Telemetry>();
        for (int i = 0; i < 150; i++)
        {
            c = Math.Clamp(c + (rnd.NextDouble() - 0.46) * 4, 44, 71);
            g = Math.Clamp(g + (rnd.NextDouble() - 0.48) * 2.4, 41, 58);
            list.Add(Reading(c, 18 + rnd.NextDouble() * 22, g, 6 + rnd.NextDouble() * 12));
        }
        return list;
    }

    // ---- apps (panel, memory, startup) ------------------------------------------------------------------------------
    static AppGroup App(string name, double gb, int count, bool prot = false)
        => new() { Key = "app:" + name.ToLowerInvariant(), Name = name, ExePath = "demo:" + name, PrivateBytes = (long)(gb * GB), Commit = (long)(gb * 1.2 * GB), Count = count, Protected = prot };

    public static List<AppGroup> Groups() => new()
    {
        App("Web browser", 2.6, 38), App("Video editor", 1.6, 6), App("Chat app", 0.8, 7), App("Code editor", 0.7, 9),
        App("Music player", 0.62, 5), App("Photo editor", 0.52, 2), App("Notes", 0.41, 4), App("Cloud sync", 0.33, 3),
        App("Desktop shell", 0.28, 2, prot: true), App("Mail client", 0.24, 3), App("Document viewer", 0.18, 1), App("Calculator", 0.05, 1),
    };

    public static List<StartupEntry> Startup() => new()
    {
        Entry("Chat app", "Your autostart folder", StartupKind.UserAutostart, 410, 7, true),
        Entry("Cloud sync", "Your background service", StartupKind.UserService, 190, 3, true),
        Entry("Music player", "Your autostart folder", StartupKind.UserAutostart, 160, 5, true),
        Entry("Game launcher", "Your autostart folder", StartupKind.UserAutostart, 0, 0, false),
        Entry("Tray updater", "For all users (system autostart)", StartupKind.SystemAutostart, 85, 1, true),
        Entry("Printer status", "For all users (system autostart)", StartupKind.SystemAutostart, 0, 0, false),
        Entry("Password prompts", "Part of the desktop", StartupKind.SystemAutostart, 12, 1, true, canChange: false),
    };

    static StartupEntry Entry(string name, string source, StartupKind kind, long mb, int procs, bool on, bool canChange = true)
        => new()
        {
            Name = name, Command = name.ToLowerInvariant().Replace(' ', '-') + " --background", ExePath = "demo:" + name, Id = name, Source = source,
            Kind = kind, Enabled = on, CanChange = canChange, RamBytes = mb * MB, ProcessCount = procs
        };

    // ---- drive health ----------------------------------------------------------------------------------------------
    public static List<DriveReport> Health()
    {
        var list = HealthyDrives();
        if (!Problem) return list;
        var ssd = list[0]; var hdd = list[1];
        ssd.CrcErrors = 786451; ssd.Attrs.First(a => a.Id == 199).Raw = 786451;
        hdd.Reallocated = 296; hdd.Attrs.First(a => a.Id == 5).Raw = 296;
        return list;
    }

    /// <summary>Remembered numbers eleven days old that match <see cref="Health"/> in problem mode: the damage has not grown since.</summary>
    public static void SeedHealthBaseline()
    {
        var then = DateTime.Now.AddDays(-11);
        var store = new BaselineStore();
        store.Drives["Sample SATA SSD 1TB"] = new DriveBaseline { CrcErrors = 786451, CrcSince = then, LifeLeftPct = 97, Since = then };
        store.Drives["Sample hard disk 2TB"] = new DriveBaseline { Reallocated = Worse ? 290 : 296, CrcErrors = 0, CrcSince = then, Since = then };
        JsonStore.Save("drivehealth.json", store);
    }

    static List<DriveReport> HealthyDrives()
    {
        SmartAttr A(int id, int v, int w, int t, long raw) => new() { Id = id, Name = DriveHealth.AttrName(id), Value = v, Worst = w, Threshold = t, Raw = raw };
        return new()
        {
            new DriveReport
            {
                Number = 0, Model = "Sample SATA SSD 1TB", Firmware = "1.02", Bus = "SATA", IsSsd = true, SizeBytes = 1000L * 1000 * 1000 * 1000,
                Letters = new() { "/" }, TempC = 34, LifeLeftPct = 97, LifeSource = "Wear leveling count (attribute 177)",
                Reallocated = 0, Pending = 0, Uncorrectable = 0, CrcErrors = 0, PowerOnHours = 4180, WrittenTb = 18.4,
                State = HealthState.Good, Method = "ATA SMART (UDisks2)",
                Attrs = new() { A(5, 100, 100, 10, 0), A(9, 99, 99, 0, 4180), A(12, 99, 99, 0, 612), A(177, 97, 97, 0, 61), A(194, 66, 52, 0, 34), A(197, 100, 100, 0, 0), A(199, 100, 100, 0, 0), A(241, 99, 99, 0, 35937500000) }
            },
            new DriveReport
            {
                Number = 1, Model = "Sample hard disk 2TB", Firmware = "CC45", Bus = "SATA", IsSsd = false, SizeBytes = 2000L * 1000 * 1000 * 1000,
                Letters = new() { "/mnt/data" }, TempC = 31, Reallocated = 0, Pending = 0, Uncorrectable = 0, CrcErrors = 0, PowerOnHours = 15900,
                State = HealthState.Good, Method = "ATA SMART (UDisks2)",
                Attrs = new() { A(1, 100, 100, 16, 0), A(5, 100, 100, 5, 0), A(9, 82, 82, 0, 15900), A(194, 69, 42, 0, 31), A(197, 100, 100, 0, 0), A(198, 100, 100, 0, 0) }
            },
        };
    }

    // ---- sessions (written into the demo state folder, then read by the normal code) -----------------------------------
    public static void SeedSessions()
    {
        var now = DateTime.Now;
        PingBrief P(double avg, double max, double loss, int spikes, int lost = 0, DateTime? maxAt = null) => new() { Avg = avg, Max = max, LossPct = loss, Spikes = spikes, Count = 1200, Lost = lost, MaxAt = maxAt };
        var items = new List<SessionEntry>
        {
            new()
            {
                Game = "Starfall Arena", Start = now.Date.AddHours(Math.Min(19, Math.Max(0, now.Hour - 2))), DurationSec = 5 * 3600 / 4 + 420,
                CpuTempPeak = 71, CpuTempAvg = 62, GpuTempPeak = 68, GpuTempAvg = 63, CpuLoadPeak = 78, CpuLoadAvg = 41, GpuLoadPeak = 99, GpuLoadAvg = 91,
                RamPeakGb = 14.2, RamPeakPct = 44, VramPeakGb = 6.8, Router = P(2, 11, 0, 0), Internet = P(17, 64, 0, 0)
            },
            new()
            {
                Game = "Pixel Quest", Start = now.Date.AddDays(-1).AddHours(21), DurationSec = 2 * 3600 + 900,
                CpuTempPeak = 83, CpuTempAvg = 74, GpuTempPeak = 79, GpuTempAvg = 72, CpuLoadPeak = 96, CpuLoadAvg = 63, GpuLoadPeak = 99, GpuLoadAvg = 97,
                RamPeakGb = 21.6, RamPeakPct = 68, VramPeakGb = 9.9, Router = P(3, 18, 0, 0), Internet = P(29, 310, 1.8, 14, 22, now.Date.AddDays(-1).AddHours(21).AddMinutes(47)),
            },
            new()
            {
                Game = "Orbit Racing", Start = now.Date.AddDays(-3).AddHours(18), DurationSec = 3600 + 1500,
                CpuTempPeak = 96, CpuTempAvg = 88, GpuTempPeak = 84, GpuTempAvg = 80, CpuLoadPeak = 100, CpuLoadAvg = 88, GpuLoadPeak = 100, GpuLoadAvg = 99,
                CpuThrottled = true, GpuThrottled = true, GpuThrottleSec = 95, RamPeakGb = 18.1, RamPeakPct = 56, VramPeakGb = 7.4,
                Router = P(2, 9, 0, 0), Internet = P(21, 88, 0, 0), Alerts = new() { "CPU is very hot" }
            },
        };
        foreach (var e in items) e.End = e.Start.AddSeconds(e.DurationSec);
        JsonStore.Save("sessions.json", new SessionStore { Items = items });
    }

    // ---- network ----------------------------------------------------------------------------------------------------
    public static List<PingSample> Pings()
    {
        var rnd = new Random(11);
        var list = new List<PingSample>();
        var t0 = DateTime.Now.AddMinutes(-10);
        for (int i = 0; i < 200; i++)
        {
            double? router = 1.2 + rnd.NextDouble() * 1.8;
            double? net = 15 + rnd.NextDouble() * 6 + (i % 47 == 0 ? 8 : 0);
            if (i == 61) router = null;                  // one lost packet
            if (i == 94) net = 212;
            if (i == 133) net = 128;
            if (i == 151) net = 1840;                    // far above the 500 ms top of the chart
            list.Add(new PingSample(t0.AddSeconds(i * 3), router, net));
        }
        return list;
    }

    // ---- biggest folders ---------------------------------------------------------------------------------------------
    public static DirNode DiskTree()
    {
        DirNode D(string name, DirNode? parent, params (string name, double gb)[] files)
        {
            var n = new DirNode { Name = name, FullPath = parent == null ? name : parent.FullPath.TrimEnd('/') + "/" + name, Parent = parent, Newest = DateTime.UtcNow.AddDays(-9) };
            foreach (var (fn, g) in files) { long b = (long)(g * GB); n.OwnBytes += b; n.Files++; n.BigFiles.Add((fn, b)); }
            n.Files += 40 + (long)(files.Sum(f => f.gb) * 30);
            n.OwnBytes += 120 * MB;
            n.Size = n.OwnBytes;
            return n;
        }
        DirNode Add(DirNode parent, DirNode child)
        {
            parent.Children.Add(child); parent.Size += child.Size; parent.Files += child.Files; parent.Dirs += child.Dirs + 1;
            return child;
        }
        var root = D("/home/user", null);
        var games = D("Games", root);
        foreach (var (n, a, b) in new[] { ("Starfall Arena", 41.0, 6.0), ("Pixel Quest", 28.0, 4.0), ("Orbit Racing", 22.0, 3.0), ("Dungeon Tales", 17.0, 2.0), ("Puzzle Pack", 6.0, 1.0) })
            Add(games, D(n, games, ("content.pak", a), ("textures.pak", b)));
        var videos = D("Videos", root);
        foreach (var (n, g) in new[] { ("Holiday clips", 22.0), ("Screen recordings", 17.0), ("Exports", 11.0), ("Raw footage", 8.0) })
            Add(videos, D(n, videos, ("clip-01.mp4", g * 0.6), ("clip-02.mp4", g * 0.35)));
        var projects = D("Projects", root);
        foreach (var (n, g) in new[] { ("website", 4.2), ("mobile-app", 3.1), ("data-tools", 2.4), ("scripts", 0.4) })
            Add(projects, D(n, projects, ("build-cache.bin", g)));
        var backups = D("Backups", root, ("laptop-image.img", 17.5));
        var downloads = D("Downloads", root, ("installer.iso", 5.6), ("dataset.zip", 4.1), ("archive.tar.zst", 2.2));
        var music = D("Music", root, ("library.flac", 8.9));
        foreach (var c in new[] { games, videos, projects, backups, downloads, music }) Add(root, c);
        root.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
        return root;
    }
}
