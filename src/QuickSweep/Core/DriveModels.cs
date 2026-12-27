namespace QuickSweep.Core;

public sealed class SmartAttr
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Value { get; set; }
    public int Worst { get; set; }
    public int Threshold { get; set; }
    public long Raw { get; set; }
}

public enum HealthState { Unknown, Good, Warning, Critical }

public sealed class DriveReport
{
    public int Number { get; set; }
    public string Model { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Firmware { get; set; } = "";
    public string Bus { get; set; } = "";
    public long SizeBytes { get; set; }
    public bool IsSsd { get; set; }
    public List<string> Letters { get; set; } = new();
    public List<SmartAttr> Attrs { get; set; } = new();
    public double? TempC { get; set; }
    public double? LifeLeftPct { get; set; }
    public string LifeSource { get; set; } = "";
    public long? Reallocated { get; set; }
    public long? Pending { get; set; }
    public long? Uncorrectable { get; set; }
    public long? CrcErrors { get; set; }
    public long? PowerOnHours { get; set; }
    public double? WrittenTb { get; set; }
    public HealthState State { get; set; } = HealthState.Unknown;
    public List<string> Findings { get; set; } = new();
    public string? Error { get; set; }
    public string Method { get; set; } = "";
    /// <summary>The numbers that matter went up since the remembered baseline (sectors, CRC errors) or the wear dropped.</summary>
    public bool Degrading { get; set; }
    /// <summary>What is wrong, as the end of a sentence about the drive: "has old damage", "is failing"... Empty when healthy.</summary>
    public string Headline { get; set; } = "";
    public string Key => string.IsNullOrWhiteSpace(Serial) ? Model : Serial;
}

/// <summary>Values remembered between checks, to notice a drive that is getting worse.</summary>
public sealed class DriveBaseline
{
    public long Reallocated { get; set; }
    public long Pending { get; set; }
    public long Uncorrectable { get; set; }
    /// <summary>Null in baselines written before 1.0.3: unknown, so a high count is not mistaken for a rising one.</summary>
    public long? CrcErrors { get; set; }
    public DateTime? CrcSince { get; set; }
    public double? LifeLeftPct { get; set; }
    public DateTime Since { get; set; } = DateTime.Now;
}
public sealed class BaselineStore { public Dictionary<string, DriveBaseline> Drives { get; set; } = new(); }
