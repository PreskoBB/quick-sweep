using System.Text.Json;
using QuickSweep.Core;

namespace QuickSweep.Ui;

/// <summary><c>--dump=&lt;file&gt;</c>: the live readings as JSON. Samples by itself, so it works next to a running instance.</summary>
internal static class Dump
{
    public static int Run(string file)
    {
        var monitor = new SystemMonitor(AppSettings.Load());
        // not Start(): that clears the game flag a running instance owns
        monitor.Cpu.Open();
        monitor.Ping.Start();
        monitor.SampleNow();
        Thread.Sleep(3500);
        monitor.SampleNow();
        monitor.RefreshGroups();
        var health = new List<DriveReport>();
        try { health = DriveHealth.ReadAll(includeHdd: false); DriveHealth.ApplyBaseline(health, save: false); }
        catch (Exception e) { Log.Write("dump, drive health: " + e.Message); }
        monitor.Ping.Stop();
        // the sample may have seen a game start and written the flag; with no instance around nobody else would remove it
        if (SingleInstance.TryAcquire()) { GamingFlag.Clear(); SingleInstance.Release(); }
        try { File.WriteAllText(file, Json(monitor, health)); return 0; }
        catch (Exception e) { Console.Error.WriteLine("Could not write the file: " + e.Message); return 2; }
    }

    internal static string Json(SystemMonitor mon, IReadOnlyList<DriveReport> health)
    {
        var t = mon.Latest;
        var o = new
        {
            t.Time, t.CpuTemp, t.CpuLoad, t.CpuClock, t.CpuPower, t.CpuStatus,
            t.Gpu, t.Mem, t.Drives, UptimeHours = t.Uptime.TotalHours,
            Health = health.Select(h => new { h.Number, h.Model, h.Letters, h.IsSsd, h.Bus, State = h.State.ToString(), h.TempC, h.LifeLeftPct, h.Reallocated, h.Pending, h.Uncorrectable, h.PowerOnHours, h.Error, h.Findings }),
            Alerts = mon.Alerts.Active.Select(a => a.Title),
            PingRouterAddress = mon.Ping.RouterAddress,
            mon.Cpu.SensorName, mon.Cpu.CpuName,
            StateFolder = Paths.Data, StateFolderRefused = Paths.Refused,
            Top = mon.LastGroups.Take(8).Select(g => new { g.Name, g.Count, MB = g.PrivateBytes / 1048576, g.Protected })
        };
        return JsonSerializer.Serialize(o, new JsonSerializerOptions { WriteIndented = true, IncludeFields = true });
    }
}
