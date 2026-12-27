using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using QuickSweep.Core;

namespace QuickSweep.Ui;

public sealed class SessionVM
{
    public string Game { get; set; } = "";
    public string When { get; set; } = "";
    public string Verdict { get; set; } = "";
    public string CpuTemp { get; set; } = "";
    public string GpuTemp { get; set; } = "";
    public string Loads { get; set; } = "";
    public string Duration { get; set; } = "";
    public string Memory { get; set; } = "";
    public string Throttle { get; set; } = "";
    public string RouterLine { get; set; } = "";
    public string NetLine { get; set; } = "";
    public string Extra { get; set; } = "";
    /// <summary>Worst ping and lost packets of the game; empty (and hidden) when there was neither a spike nor a loss.</summary>
    public string PingTrouble { get; set; } = "";
    public IBrush VerdictBrush { get; set; } = Palette.Good;
    public bool HasPingTrouble => PingTrouble.Length > 0;
    public bool HasExtra => Extra.Length > 0;

    public static SessionVM From(SessionEntry e)
    {
        var v = new SessionVM
        {
            Game = e.Game,
            When = FormatWhen(e.Start),
            Duration = FormatDuration(e.DurationSec),
            CpuTemp = e.CpuTempPeak is double cp ? $"{cp:0} °C peak · {e.CpuTempAvg:0} avg" : "no CPU temperature sensor",
            GpuTemp = e.GpuTempPeak is > 0 ? $"{e.GpuTempPeak:0} °C peak · {e.GpuTempAvg:0} avg" : "no temperature sensor on this GPU",
            Loads = $"CPU {e.CpuLoadPeak:0}% · GPU {e.GpuLoadPeak:0}%",
            // \u00a0: the columns are narrow, so a line may break at a "·" and nowhere inside a value
            Memory = $"RAM\u00a0{e.RamPeakGb:0.0}\u00a0GB\u00a0({e.RamPeakPct:0}%)" + (e.VramPeakGb > 0 ? $" · VRAM\u00a0{e.VramPeakGb:0.0}\u00a0GB" : ""),
            Throttle = (e.CpuThrottled || e.GpuThrottled)
                ? string.Join(", ", new[] { e.CpuThrottled ? "CPU hit the 95 °C limit" : null, e.GpuThrottled ? $"GPU slowed by heat ({e.GpuThrottleSec} s)" : null }.Where(s => s != null))
                : "None",
            RouterLine = Ping(e.Router),
            NetLine = Ping(e.Internet),
            PingTrouble = PingReport.SessionLine(e.Router, e.Internet)
        };
        bool hot = (e.CpuTempPeak ?? 0) >= 90 || (e.GpuTempPeak ?? 0) >= 83;
        if (e.CpuThrottled || e.GpuThrottled) { v.Verdict = "Thermal throttling detected: the PC slowed itself down to stay cool."; v.VerdictBrush = Palette.Bad; }
        else if (hot) { v.Verdict = "Ran hot, but did not throttle."; v.VerdictBrush = Palette.Warn; }
        else if (e.Internet.Spikes >= 10 || e.Internet.LossPct >= 2) { v.Verdict = "PC was fine; the connection had trouble."; v.VerdictBrush = Palette.Warn; }
        else { v.Verdict = "Healthy: cool, no throttling, steady connection."; v.VerdictBrush = Palette.Good; }
        v.Extra = e.Alerts.Count > 0 ? "Alerts during play: " + string.Join("; ", e.Alerts) : "";
        return v;
    }

    static string Ping(PingBrief p)
        => p.Count == 0 ? "no data" : $"avg\u00a0{p.Avg:0}\u00a0ms · max\u00a0{p.Max:0}\u00a0ms · loss\u00a0{p.LossPct:0.#}% · {p.Spikes}\u00a0spike{(p.Spikes == 1 ? "" : "s")}";

    static string FormatDuration(int sec)
    {
        var t = TimeSpan.FromSeconds(sec);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{t.Minutes} min {t.Seconds} s";
    }

    static string FormatWhen(DateTime d)
    {
        if (d.Date == DateTime.Today) return "Today " + d.ToString("HH:mm");
        if (d.Date == DateTime.Today.AddDays(-1)) return "Yesterday " + d.ToString("HH:mm");
        return d.ToString("ddd d MMM HH:mm");
    }
}

public partial class SessionsPage : UserControl, IPage
{
    readonly SystemMonitor _mon;
    bool _pending;

    public SessionsPage() : this(App.Mon) { }

    public SessionsPage(SystemMonitor mon)
    {
        InitializeComponent();
        _mon = mon;
        LiveCard.Background = Palette.Frozen("#1F3340");
        LiveCard.BorderBrush = Palette.Frozen("#2F5F7A");
        Load();
    }

    public void OnShown() { Load(); _mon.Sampled += OnSampled; _mon.SessionSaved += OnSaved; UpdateLive(); }
    public void OnHidden() { _mon.Sampled -= OnSampled; _mon.SessionSaved -= OnSaved; }

    void OnSaved(SessionEntry e) => Dispatcher.UIThread.Post(Load);
    void OnSampled(Telemetry t)
    {
        if (_pending) return; _pending = true;
        Dispatcher.UIThread.Post(() => { _pending = false; UpdateLive(); });
    }

    void UpdateLive()
    {
        LiveCard.IsVisible = _mon.Recorder.Recording;
        if (!_mon.Recorder.Recording) return;
        var el = DateTime.Now - _mon.Recorder.Started;
        LiveTitle.Text = $"Recording: {_mon.Recorder.GameName}";
        LiveLine.Text = $"{(int)el.TotalMinutes} min so far. A summary is saved when the game closes; nothing pops up while you play.";
    }

    void Load()
    {
        var items = SessionRecorder.Load().Take(20).Select(SessionVM.From).ToList();
        List.ItemsSource = items;
        EmptyText.IsVisible = items.Count == 0;
    }
}
