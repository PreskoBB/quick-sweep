using Avalonia.Controls;
using Avalonia.Threading;
using QuickSweep.Core;

namespace QuickSweep.Ui;

public partial class NetworkPage : UserControl, IPage
{
    readonly SystemMonitor _mon;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };

    public NetworkPage() : this(App.Mon) { }

    public NetworkPage(SystemMonitor mon)
    {
        InitializeComponent();
        _mon = mon;
        _timer.Tick += (_, _) => Update();
    }

    public void OnShown() { Update(); _timer.Start(); }
    public void OnHidden() => _timer.Stop();

    /// <summary>Screenshots: puts the hover readout on the first lost packet of the router chart and the worst reply of the internet chart.</summary>
    public void DemoHover()
    {
        Update();
        int lost = RouterChart.IndexOfFirstLost();
        RouterChart.PinHover(lost >= 0 ? lost : RouterChart.IndexOfMax());
        NetChart.PinHover(NetChart.IndexOfMax());
    }

    void Update()
    {
        var hist = _mon.Ping.History(DateTime.Now.AddMinutes(-10));
        var times = hist.Select(s => s.T).ToList();
        RouterChart.SetData(times, hist.Select(s => s.RouterMs).ToList());
        NetChart.SetData(times, hist.Select(s => s.NetMs).ToList());
        var (r, n) = PingMonitor.Summarize(hist);
        RouterTitle.Text = string.IsNullOrEmpty(_mon.Ping.RouterAddress) ? "Router" : $"Router ({_mon.Ping.RouterAddress})";
        RouterStats.Text = PingReport.StatsLine(r); NetStats.Text = PingReport.StatsLine(n);
        if (!_mon.Settings.PingEnabled) { Verdict.Text = "Ping monitor is switched off (Settings)."; Verdict.Foreground = Palette.Muted; VerdictSub.Text = ""; return; }
        if (hist.Count < 5) { Verdict.Text = "Collecting data..."; Verdict.Foreground = Palette.Muted; VerdictSub.Text = ""; return; }
        bool routerBad = r.Spikes >= 3 || r.LossPct >= 2, netBad = n.Spikes >= 3 || n.LossPct >= 2;
        if (!routerBad && !netBad) { Verdict.Text = "The connection looks steady."; Verdict.Foreground = Palette.Good; VerdictSub.Text = "No lag spikes or packet loss in the last 10 minutes. If a game still lags, look at the PC (Sessions page) or the game servers."; }
        else if (!routerBad) { Verdict.Text = "Your network is fine; the internet side is struggling."; Verdict.Foreground = Palette.Warn; VerdictSub.Text = "Replies from your router are steady, but 1.1.1.1 spikes. That points to your provider or the route, not your PC or Wi-Fi."; }
        else { Verdict.Text = "The trouble starts inside your own network."; Verdict.Foreground = Palette.Bad; VerdictSub.Text = "Even your router answers late or drops packets. Check the cable or Wi-Fi, the router, or something saturating the line (downloads, torrents, cloud sync)."; }
    }
}
