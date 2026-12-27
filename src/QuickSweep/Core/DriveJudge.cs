using System.Globalization;

namespace QuickSweep.Core;

/// <summary>The judgement: what a table of SMART attributes means and whether it got worse. Knows nothing about how it was read.</summary>
public static unsafe partial class DriveHealth
{
    static readonly Dictionary<int, string> Names = new()
    {
        [1] = "Read error rate", [3] = "Spin-up time", [4] = "Start/stop count", [5] = "Reallocated sectors", [7] = "Seek error rate",
        [9] = "Power-on hours", [10] = "Spin retry count", [12] = "Power cycle count", [169] = "Remaining lifetime", [170] = "Available reserved space",
        [171] = "Program fail count", [172] = "Erase fail count", [173] = "Average block erase count", [174] = "Unexpected power loss",
        [175] = "Power-loss protection failure", [177] = "Wear leveling count", [179] = "Used reserved blocks", [180] = "Unused reserved blocks",
        [181] = "Program fail count", [182] = "Erase fail count", [183] = "SATA downshift errors", [184] = "End-to-end error", [187] = "Reported uncorrectable errors",
        [188] = "Command timeout", [189] = "High fly writes", [190] = "Airflow temperature", [191] = "G-sense errors", [192] = "Power-off retract count",
        [193] = "Load cycle count", [194] = "Temperature", [195] = "Hardware ECC recovered", [196] = "Reallocation events", [197] = "Pending sectors",
        [198] = "Offline uncorrectable", [199] = "UDMA CRC errors", [202] = "Percent lifetime remaining", [206] = "Write error rate", [231] = "SSD life left",
        [232] = "Available reserved space", [233] = "Media wearout indicator", [234] = "Total NAND writes", [241] = "Total LBAs written", [242] = "Total LBAs read", [246] = "Total host sector writes",
    };

    public static string AttrName(int id) => Names.TryGetValue(id, out var n) ? n : $"Attribute {id}";

    public static List<SmartAttr> ParseAttributes(byte[] data, byte[]? thr)
    {
        var list = new List<SmartAttr>();
        for (int i = 0; i < 30; i++)
        {
            int o = 2 + i * 12;
            int id = data[o];
            if (id == 0) continue;
            long raw = 0;
            for (int b = 5; b >= 0; b--) raw = (raw << 8) | data[o + 5 + b];
            int threshold = 0;
            if (thr != null) for (int k = 0; k < 30; k++) if (thr[2 + k * 12] == id) { threshold = thr[2 + k * 12 + 1]; break; }
            list.Add(new SmartAttr { Id = id, Name = AttrName(id), Value = data[o + 3], Worst = data[o + 4], Threshold = threshold, Raw = raw });
        }
        return list;
    }

    public static void Summarize(DriveReport d)
    {
        SmartAttr? A(int id) => d.Attrs.FirstOrDefault(a => a.Id == id);
        long Raw32(SmartAttr? a) => a == null ? 0 : a.Raw & 0xFFFFFFFF;
        if ((A(194) ?? A(190)) is { } t) d.TempC = t.Raw & 0xFF;
        if (A(5) is { } r5) d.Reallocated = Raw32(r5);
        if (A(197) is { } r197) d.Pending = Raw32(r197);
        if ((A(198) ?? A(187)) is { } r198) d.Uncorrectable = Raw32(r198);
        if (A(199) is { } crc) d.CrcErrors = Raw32(crc);
        if (A(9) is { } poh) d.PowerOnHours = poh.Raw & 0xFFFFFFFF;
        foreach (var id in new[] { 231, 202, 233, 177, 169 })
            if (A(id) is { } life && life.Value is > 0 and <= 100) { d.LifeLeftPct = life.Value; d.LifeSource = $"{life.Name} (attribute {id})"; break; }
        if (d.IsSsd && A(241) is { } w) d.WrittenTb = Math.Round((w.Raw & 0xFFFFFFFFFFFF) * 512.0 / 1e12, 1);
    }

    static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
    static string Day(DateTime t) => t.ToString("d MMM", CultureInfo.InvariantCulture);

    /// <summary>
    /// Judges a drive. <paramref name="b"/> is what was remembered about it earlier (null on the first sight).
    /// Rules: pending or uncorrectable sectors, a growing reallocated count and a failed vendor threshold are Critical;
    /// a reallocated count that has stayed the same since the baseline is Warning ("old damage"); interface CRC errors
    /// point at the cable, not the drive: Warning, Critical only while the count is still rising.
    /// </summary>
    public static void Evaluate(DriveReport d, DriveBaseline? b = null)
    {
        var f = d.Findings; f.Clear();
        d.Degrading = false; d.Headline = "";
        var state = d.Attrs.Count == 0 ? HealthState.Unknown : HealthState.Good;
        int rank = 0;
        // rank decides the headline: 6 getting worse, 5 failing, 4 wearing faster, 3 old damage, 2 cable, 1 other
        void Add(HealthState s, int r, string headline, string text)
        {
            f.Add(text);
            if (s > state) state = s;
            if (r > rank) { rank = r; d.Headline = headline; }
        }
        static string S(long n, string word) => n == 1 ? word : word + "s";

        foreach (var a in d.Attrs)
            if (a.Threshold > 0 && a.Value > 0 && a.Value <= a.Threshold && a.Id != 1 && a.Id != 7)
                Add(HealthState.Critical, 5, "is failing", a.Id >= 1010 ? a.Name + "." : $"{a.Name}: value {a.Value} reached its failure threshold {a.Threshold}.");     // 1010 and up: a warning in the drive's own words, not a value

        if (d.Reallocated is long ra && ra > 0)
        {
            if (b != null && ra > b.Reallocated)
            {
                d.Degrading = true;
                Add(HealthState.Critical, 6, "is getting worse", $"Reallocated sectors rose from {N(b.Reallocated)} to {N(ra)} since {Day(b.Since)}: the drive is failing. Back up now and plan a replacement.");
            }
            else if (b != null)
                Add(HealthState.Warning, 3, "has old damage", $"{N(ra)} reallocated {S(ra, "sector")}, unchanged since {Day(b.Since)}. Keep a backup of anything important on it.");
            else
                Add(HealthState.Warning, 3, "has reallocated sectors", $"{N(ra)} reallocated {S(ra, "sector")}, first seen now; Quick Sweep tells you if the number grows. Keep a backup of anything important on it.");
        }
        if (d.Pending is long pe && pe > 0)
        {
            bool grew = b != null && pe > b.Pending;
            if (grew) d.Degrading = true;
            Add(HealthState.Critical, grew ? 6 : 5, grew ? "is getting worse" : "is failing",
                $"{N(pe)} {S(pe, "sector")} the drive cannot read until rewritten (pending reallocation)" + (grew ? $", up from {N(b!.Pending)} on {Day(b.Since)}." : ".") + " Back up now.");
        }
        if (d.Uncorrectable is long un && un > 0)
        {
            bool grew = b != null && un > b.Uncorrectable;
            if (grew) d.Degrading = true;
            Add(HealthState.Critical, grew ? 6 : 5, grew ? "is getting worse" : "is failing",
                $"{N(un)} uncorrectable read {S(un, "error")}" + (grew ? $", up from {N(b!.Uncorrectable)} on {Day(b.Since)}." : ".") + " Back up now.");
        }
        if (d.LifeLeftPct is double life)
        {
            if (life <= 10) Add(HealthState.Critical, 5, "is nearly worn out", $"SSD life left is only {life:0}%: replace it soon.");
            else if (life <= 25) Add(HealthState.Warning, 1, "is wearing out", $"SSD life left {life:0}%.");
            if (b?.LifeLeftPct is double bl && life <= bl - 2)
            {
                d.Degrading = true;
                Add(HealthState.Warning, 4, "is wearing fast", $"SSD life left went from {bl:0}% to {life:0}% since {Day(b.Since)}.");
            }
        }
        if (d.TempC is double temp)
        {
            if (d.IsSsd ? temp >= 75 : temp >= 60) Add(HealthState.Critical, 5, "is too hot", $"Temperature {temp:0} °C is too high.");
            else if (d.IsSsd ? temp >= 65 : temp >= 52) Add(HealthState.Warning, 1, "is running warm", $"Temperature {temp:0} °C is warm.");
        }
        if (d.CrcErrors is long crcs && crcs > 100)
        {
            if (b?.CrcErrors is long bc && crcs > bc)
            {
                d.Degrading = true;
                Add(HealthState.Critical, 6, "has a cable problem that is getting worse",
                    $"{N(crcs)} interface (CRC) errors, up from {N(bc)} on {Day(b.CrcSince ?? b.Since)}. Reseat or replace the SATA cable now; the drive itself is probably fine.");
            }
            else
                Add(HealthState.Warning, 2, "has a cable problem",
                    $"{N(crcs)} interface (CRC) errors" + (b?.CrcErrors != null ? $", not rising since {Day(b.CrcSince ?? b.Since)}" : "") + ". Cable problem: reseat or replace the SATA cable.");
        }
        d.State = state;
    }

    // ---- degradation vs. the remembered baseline ---------------------------------------------
    static DriveBaseline Capture(DriveReport d, DateTime now) => new()
    {
        Reallocated = d.Reallocated ?? 0, Pending = d.Pending ?? 0, Uncorrectable = d.Uncorrectable ?? 0,
        CrcErrors = d.CrcErrors, CrcSince = d.CrcErrors != null ? now : null, LifeLeftPct = d.LifeLeftPct, Since = now
    };

    /// <summary>Judges every drive against the stored baseline (creating one on first sight) and saves changes.</summary>
    public static void ApplyBaseline(List<DriveReport> reports, bool save = true)
    {
        var store = JsonStore.Load<BaselineStore>("drivehealth.json");
        if (ApplyBaseline(reports, store, DateTime.Now) && save) JsonStore.Save("drivehealth.json", store);
    }

    /// <summary>Same, on an in-memory store. Returns true when the store changed.</summary>
    public static bool ApplyBaseline(List<DriveReport> reports, BaselineStore store, DateTime now)
    {
        bool changed = false;
        foreach (var d in reports.Where(r => r.Attrs.Count > 0))
        {
            if (!store.Drives.TryGetValue(d.Key, out var b))
            {
                store.Drives[d.Key] = Capture(d, now);
                changed = true;
                Evaluate(d, null);
                continue;
            }
            // a baseline from before CRC was stored: start remembering it now, do not call a high count "rising"
            if (b.CrcErrors == null && d.CrcErrors != null) { b.CrcErrors = d.CrcErrors; b.CrcSince = now; changed = true; }
            // counters that went down (a repaired sector, a replaced cable): lower the baseline so a later rise is noticed
            if (d.Reallocated is long r && r < b.Reallocated) { b.Reallocated = r; changed = true; }
            if (d.Pending is long p && p < b.Pending) { b.Pending = p; changed = true; }
            if (d.Uncorrectable is long u && u < b.Uncorrectable) { b.Uncorrectable = u; changed = true; }
            if (d.CrcErrors is long c && b.CrcErrors is long bc && c < bc) { b.CrcErrors = c; b.CrcSince = now; changed = true; }
            Evaluate(d, b);
        }
        return changed;
    }

    /// <summary>Accept today's numbers as the new normal.</summary>
    public static void ResetBaseline(IEnumerable<DriveReport> reports)
    {
        var store = JsonStore.Load<BaselineStore>("drivehealth.json");
        var now = DateTime.Now;
        foreach (var d in reports.Where(r => r.Attrs.Count > 0))
            store.Drives[d.Key] = Capture(d, now);
        JsonStore.Save("drivehealth.json", store);
    }
}
