using System.Globalization;

namespace QuickSweep.Core;

/// <summary>
/// CPU temperature from hwmon (k10temp, zenpower, coretemp, other CPU chips) or a CPU thermal zone, clock from cpufreq, name from
/// /proc/cpuinfo. hwmonN numbers change between boots and drivers load late, so chips are found by name and found again when a file is gone.
/// Power is shown where a driver offers it (zenpower); the RAPL counters are readable by root only on current kernels.
/// </summary>
public sealed class CpuSensor : IDisposable
{
    public string Status { get; private set; } = "not started";
    public double? TempC { get; private set; }
    public double? PowerW { get; private set; }
    public double? ClockMhz { get; private set; }
    public string SensorName { get; private set; } = "";
    public string CpuName { get; private set; } = "";

    static readonly TimeSpan SearchAgain = TimeSpan.FromSeconds(30);
    record struct Temp(string Input, string Label);
    List<Temp> _temps = new();
    List<string> _power = new();
    string[] _freq = Array.Empty<string>();
    string _chip = "";
    DateTime _searched = DateTime.MinValue;
    int _version = -1;
    string _vendor = "";

    /// <summary>The CPU-like chips that are not one of the three big ones, by hwmon name.</summary>
    static readonly string[] OtherChips = { "cpu_thermal", "cpu0_thermal", "cpu1_thermal", "soc_thermal", "k8temp", "via_cputemp" };
    /// <summary>Laptop board chips with a sensor labelled "CPU".</summary>
    static readonly string[] LabelledCpu = { "thinkpad", "dell_smm" };
    static readonly string[] ZoneTypes = { "x86_pkg_temp", "cpu-thermal", "cpu_thermal" };

    public void Open()
    {
        ReadName();
        Search();
        Update();
    }

    public void Update()
    {
        if (_version != Host.Version) { _version = Host.Version; ReadName(); Search(); }
        else if (_temps.Count == 0 && DateTime.UtcNow - _searched > SearchAgain) Search();

        if (!ReadTemp(out bool gone) && gone) { Search(); ReadTemp(out _); }
        PowerW = null;
        foreach (var p in _power)
            if (Host.ReadLong(p) is long uw && uw >= 0) PowerW = (PowerW ?? 0) + uw / 1_000_000.0;
        ReadClock();
        Status = TempC != null ? "ok" : Missing();
    }

    bool ReadTemp(out bool gone)
    {
        double? best = null; string label = ""; gone = false;
        foreach (var t in _temps)
        {
            if (Host.ReadLong(t.Input) is not long milli) { gone = true; continue; }
            double c = milli / 1000.0;
            if (c <= 0 || c > 150) continue;
            if (best == null || c > best) { best = c; label = t.Label; }
        }
        TempC = best;
        SensorName = best == null ? "" : _chip + " " + label;
        return best != null;
    }

    // ---- finding the sensors ------------------------------------------------------------------------------------------

    record Chip(string Dir, string Name, List<(int n, string label)> Inputs);

    static List<Chip> Chips()
    {
        var list = new List<Chip>();
        foreach (var h in Host.Dirs("/sys/class/hwmon"))
        {
            var dir = "/sys/class/hwmon/" + h;
            if (Host.Read1(dir + "/name") is not { Length: > 0 } name) continue;
            var inputs = new List<(int, string)>();
            foreach (var f in Host.Files(dir))
                if (f.StartsWith("temp") && f.EndsWith("_input") && int.TryParse(f[4..^6], out int n))
                    inputs.Add((n, Host.Read1($"{dir}/temp{n}_label") ?? $"temp{n}"));
            inputs.Sort((a, b) => a.Item1.CompareTo(b.Item1));
            list.Add(new Chip(dir, name, inputs));
        }
        return list;
    }

    void Search()
    {
        _searched = DateTime.UtcNow;
        _temps = new(); _power = new(); _chip = "";
        var chips = Chips();

        bool Use(string chipName, Func<Chip, List<(int n, string label)>> pick)
        {
            var found = new List<Temp>();
            foreach (var c in chips.Where(c => c.Name == chipName))
                foreach (var (n, label) in pick(c)) found.Add(new($"{c.Dir}/temp{n}_input", label));
            if (found.Count == 0) return false;
            _temps = found; _chip = chipName;
            return true;
        }

        // the first label that exists, one per chip (a second socket has its own chip)
        static Func<Chip, List<(int, string)>> First(params string[] labels) => c =>
        {
            foreach (var want in labels)
            {
                var hit = c.Inputs.Where(i => i.label.Equals(want, StringComparison.OrdinalIgnoreCase)).Take(1).ToList();
                if (hit.Count > 0) return hit;
            }
            return c.Inputs.Take(1).ToList();
        };
        Func<Chip, List<(int, string)>> coretemp = c =>
        {
            var package = c.Inputs.Where(i => i.label.StartsWith("Package id", StringComparison.OrdinalIgnoreCase)).ToList();
            return package.Count > 0 ? package : c.Inputs;            // very old chips: the hottest core
        };

        bool found = Use("k10temp", First("Tdie", "Tctl")) || Use("zenpower", First("Tdie", "Tctl")) || Use("coretemp", coretemp)
            || OtherChips.Any(n => Use(n, c => c.Inputs))
            || LabelledCpu.Any(n => Use(n, c => c.Inputs.Where(i => i.label.Equals("CPU", StringComparison.OrdinalIgnoreCase)).ToList()));
        if (!found) FindZone();

        foreach (var c in chips.Where(c => c.Name == "zenpower"))
            foreach (var f in Host.Files(c.Dir))
                if (f.StartsWith("power") && f.EndsWith("_input")) _power.Add(c.Dir + "/" + f);

        _freq = Host.Dirs("/sys/devices/system/cpu")
            .Where(d => d.Length > 3 && d.StartsWith("cpu") && char.IsDigit(d[3]))
            .Select(d => $"/sys/devices/system/cpu/{d}/cpufreq/scaling_cur_freq")
            .Where(Host.Exists).ToArray();
    }

    void FindZone()
    {
        foreach (var type in ZoneTypes)
            foreach (var z in Host.Dirs("/sys/class/thermal").Where(z => z.StartsWith("thermal_zone")))
                if (Host.Read1($"/sys/class/thermal/{z}/type") == type)
                {
                    _temps.Add(new($"/sys/class/thermal/{z}/temp", type));
                    _chip = "thermal zone";
                    return;
                }
    }

    // ---- name, clock, words -----------------------------------------------------------------------------------------------

    void ReadName()
    {
        CpuName = ""; _vendor = "";
        var info = Host.ReadText("/proc/cpuinfo");
        if (info == null) return;
        string? model = null, board = null, hardware = null;
        foreach (var line in info.Split('\n'))
        {
            int colon = line.IndexOf(':');
            if (colon < 0) continue;
            var key = line.AsSpan(0, colon).Trim();
            var value = line[(colon + 1)..].Trim();
            if (model == null && key.SequenceEqual("model name")) model = value;
            else if (_vendor.Length == 0 && key.SequenceEqual("vendor_id")) _vendor = value;
            else if (board == null && key.SequenceEqual("Model")) board = value;                  // ARM boards
            else if (hardware == null && key.SequenceEqual("Hardware")) hardware = value;
            if (model != null && _vendor.Length > 0) break;
        }
        CpuName = model ?? board ?? hardware ?? "";
    }

    void ReadClock()
    {
        double sum = 0; int n = 0;
        foreach (var f in _freq)
            if (Host.ReadLong(f) is long khz && khz > 0) { sum += khz / 1000.0; n++; }
        if (n == 0 && Host.ReadText("/proc/cpuinfo") is { } info)
            foreach (var line in info.Split('\n'))
                if (line.StartsWith("cpu MHz") && double.TryParse(line[(line.IndexOf(':') + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var mhz) && mhz > 0)
                { sum += mhz; n++; }
        ClockMhz = n == 0 ? null : sum / n;
    }

    string Missing()
    {
        if (_temps.Count > 0) return "the CPU temperature sensor gave no reading";
        if (Host.Dirs("/sys/class/hwmon").Length == 0 && _temps.Count == 0)
            return "no CPU temperature: this computer offers no temperature sensors (normal in a virtual machine or in WSL)";
        return _vendor switch
        {
            "AuthenticAMD" => "no CPU temperature sensor found: load the driver with 'sudo modprobe k10temp'",
            "GenuineIntel" => "no CPU temperature sensor found: load the driver with 'sudo modprobe coretemp'",
            _ => "no CPU temperature sensor found"
        };
    }

    public void Dispose() { }
}
