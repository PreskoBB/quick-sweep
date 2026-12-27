namespace QuickSweep.Core;

/// <summary>
/// The second graphics card of a laptop switches itself off when nothing uses it. Reading it must neither wake it nor keep it awake: a
/// suspended card is not touched, and an idle one that may sleep is left alone for a while, so the last reading is shown meanwhile.
/// </summary>
internal sealed class GpuPower
{
    public static readonly TimeSpan Rest = TimeSpan.FromSeconds(20);
    const double Idle = 3;                                   // percent load
    public const string Asleep = "The graphics card is asleep to save power; it is not woken up for a reading.";

    DateTime _restUntil;
    int _idle;
    GpuPartial? _last;
    public Func<DateTime> Clock = () => DateTime.UtcNow;

    /// <param name="read">reads the card</param>
    /// <param name="release">lets go of what keeps it awake (NVML)</param>
    public GpuPartial? Read(DrmCard? card, string label, string? name, Func<GpuPartial?> read, Action release)
    {
        if (card == null) return read();
        if (Host.Read1(card.Device + "/power/runtime_status") == "suspended")
        {
            release();
            _idle = 0; _last = null;
            return new GpuPartial { Source = label, Name = name, Note = Asleep };
        }
        bool maySleep = !card.BootVga && Host.Read1(card.Device + "/power/control") == "auto" && DrmCards.List().Count > 1;
        var now = Clock();
        if (maySleep && _last != null && now < _restUntil) return _last;
        var p = read();
        if (!maySleep || p == null) return p;
        _last = p;
        _idle = (p.Load ?? 0) < Idle ? _idle + 1 : 0;
        if (_idle >= 3) { _restUntil = now + Rest; _idle = 2; release(); }
        return p;
    }
}
