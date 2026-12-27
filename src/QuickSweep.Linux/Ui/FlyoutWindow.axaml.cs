using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using QuickSweep.Core;

namespace QuickSweep.Ui;

public partial class FlyoutWindow : Window
{
    readonly SystemMonitor _mon;
    readonly Action<string?> _openMain;
    readonly ObservableCollection<AppRow> _apps = new();
    readonly ObservableCollection<DriveRow> _drives = new();
    DateTime _shownAt = DateTime.MinValue, _lastAppsRefresh = DateTime.MinValue;
    bool _updatePending, _refreshingApps, _activated, _open;
    string _alertSig = "-";
    Screen? _screen;

    /// <summary>Set when a flyout was closed: the tray click that took the focus away must not open a new one.</summary>
    public static DateTime ClosedAt { get; private set; }

    public FlyoutWindow() : this(App.Mon, _ => { }) { }     // for the XAML loader

    public FlyoutWindow(SystemMonitor mon, Action<string?> openMain)
    {
        InitializeComponent();
        _mon = mon; _openMain = openMain;
        AppList.ItemsSource = _apps;
        DriveList.ItemsSource = _drives;
        Activated += (_, _) => _activated = true;
        // click-away: only once the window really had the focus, and not in the first moment (panels hand the focus back and forth)
        Deactivated += (_, _) => { if (_open && _activated && (DateTime.Now - _shownAt).TotalMilliseconds > 600) Close(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        SizeChanged += (_, _) => Place();
    }

    /// <summary>Fills the flyout and starts following the monitor. The window is made for one showing and closed afterwards.</summary>
    public void Begin()
    {
        AppRow.Sync(_apps, _mon.LastGroups.Take(5).ToList());     // cached rows, so the first frame has its final height
        Render(_mon.Latest);
        _mon.Sampled += OnSampled;
        _mon.PushFast();
        _open = true;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _shownAt = DateTime.Now;
        Place();
        Activate();
        RefreshApps();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_open) { _open = false; _mon.Sampled -= OnSampled; _mon.PopFast(); }
        ClosedAt = DateTime.Now;
        base.OnClosed(e);
    }

    /// <summary>Near the tray corner: where the panel is follows from the working area. A compositor that places windows itself ignores this.</summary>
    public void ShowNearTray()
    {
        Begin();
        _screen = Screens.Primary ?? Screens.All.FirstOrDefault();
        if (_screen != null) MaxHeight = Math.Max(300, _screen.WorkingArea.Height / _screen.Scaling - 16);
        Place(720);     // a first guess; corrected as soon as the real height is known
        Show();
    }

    void Place(double height = 0)
    {
        if (_screen == null) return;
        double s = _screen.Scaling, h = height > 0 ? height : Bounds.Height;
        if (h <= 0) return;
        PixelRect work = _screen.WorkingArea, all = _screen.Bounds;
        int margin = (int)Math.Round(8 * s), w = (int)Math.Round(Width * s), ph = (int)Math.Round(h * s);
        bool top = work.Y > all.Y, left = work.X > all.X;
        int x = left ? work.X + margin : work.Right - w - margin;
        int y = top ? work.Y + margin : Math.Max(work.Y + margin, work.Bottom - ph - margin);
        Position = new PixelPoint(x, y);
    }

    void OnSampled(Telemetry t)
    {
        if (_updatePending) return;
        _updatePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _updatePending = false;
            if (!_open) return;
            Render(t);
            if ((DateTime.Now - _lastAppsRefresh).TotalSeconds >= 3) RefreshApps();
        }, DispatcherPriority.Background);
    }

    public void Render(Telemetry t)
    {
        // CPU
        if (t.CpuTemp is double ct)
        {
            CpuTemp.Text = $"{ct:0}";
            CpuNote.IsVisible = false;
        }
        else
        {
            CpuTemp.Text = "--";
            CpuNote.IsVisible = true;
            CpuNote.Text = "Temperature not available";
            ToolTip.SetTip(CpuNote, t.CpuStatus.Length > 0 ? t.CpuStatus : null);
        }
        var hist = _mon.History(150);
        CpuSpark.Stroke = Palette.Heat(t.CpuTemp, 70, 80, 90);
        CpuSpark.SetData(hist.Where(x => x.CpuTemp != null).Select(x => x.CpuTemp!.Value).ToList());
        string cpuLine = $"Load {t.CpuLoad:0}%";
        if (t.CpuClock is double clk) cpuLine += $"  ·  {clk / 1000:0.0} GHz";
        if (t.CpuPower is double pw) cpuLine += $"  ·  {pw:0} W";
        CpuLine.Text = cpuLine;
        CpuBar.Value = t.CpuLoad / 100;

        // GPU
        if (t.Gpu is { } g)
        {
            GpuName.Text = GpuChooser.ShortName(g.Name);
            if (g.TempC is double gt)
            {
                GpuTemp.Text = $"{gt:0}";
                GpuSpark.Stroke = Palette.Heat(gt, 65, 75, 83);
                GpuSpark.IsVisible = true;
                GpuNote.IsVisible = false;
            }
            else
            {
                // a GPU without a temperature sensor we can read: usage and VRAM still work
                GpuTemp.Text = "--";
                GpuNote.Text = "no sensor";
                ToolTip.SetTip(GpuNote, g.Note.Length > 0 ? g.Note : null);
                GpuNote.IsVisible = true;
                GpuSpark.IsVisible = false;
            }
            GpuSpark.SetData(hist.Where(x => x.Gpu?.TempC != null).Select(x => x.Gpu!.TempC!.Value).ToList());
            string fan = g.FanPct >= 0 ? $"  ·  Fan {g.FanPct}%" : g.FanRpm > 0 ? $"  ·  Fan {g.FanRpm} rpm" : "";
            GpuLine.Text = (g.Load is double gl ? $"Load {gl:0}%" : "Load n/a") + fan;
            GpuBar.Value = (g.Load ?? 0) / 100;
            if (g.VramTotal > 0)
            {
                VramLine.Text = $"VRAM {Palette.Bytes(g.VramUsed)} of {Palette.Bytes(g.VramTotal)}";
                VramBar.Value = (double)g.VramUsed / g.VramTotal;
            }
            else if (g.VramUsed > 0) { VramLine.Text = $"VRAM {Palette.Bytes(g.VramUsed)} in use"; VramBar.Value = 0; }
            else { VramLine.Text = "VRAM n/a"; VramBar.Value = 0; }
            VramBar.Fill = VramBar.Value > 0.92 ? Palette.Warn : Palette.Accent;
        }
        else
        {
            GpuName.Text = "GPU"; GpuTemp.Text = "--"; GpuLine.Text = "No GPU found"; VramLine.Text = "";
            GpuBar.Value = 0; VramBar.Value = 0; GpuNote.IsVisible = false; GpuSpark.IsVisible = true;
            GpuSpark.SetData(Array.Empty<double>());
        }

        // memory
        var m = t.Mem;
        RamLine.Text = $"RAM  {Palette.Bytes(m.InUse)} of {Palette.Bytes(m.Total)} in use";
        RamPct.Text = $"{m.UsedPct:0}%";
        RamBar.Value = m.UsedPct / 100; RamBar.Fill = m.UsedPct > 92 ? Palette.Bad : m.UsedPct > 82 ? Palette.Warn : Palette.Accent;
        var (swapUsed, swapTotal) = SwapOf(m);
        double swapPct = swapTotal > 0 ? 100.0 * swapUsed / swapTotal : 0;
        SwapLine.Text = swapTotal > 0 ? $"Swap  {Palette.Bytes(swapUsed)} of {Palette.Bytes(swapTotal)} in use" : "Swap  none on this system";
        SwapPct.Text = swapTotal > 0 ? $"{swapPct:0}%" : "";
        SwapBar.Value = swapPct / 100; SwapBar.Fill = swapPct > 90 ? Palette.Bad : swapPct > 75 ? Palette.Warn : Palette.Accent;

        // drives
        SyncDrives(t.Drives);
        UptimeText.Text = "Up " + FormatUptime(t.Uptime);

        // games
        var game = _mon.Watcher.Current;
        GameLine.Text = game == null ? "Waiting for a game. Each game gets a short health summary when it closes." : $"Playing {game.Name}: recording this session.";

        // alerts
        var alerts = _mon.Alerts.Active;
        // rebuild the banners only when something changed: a click must not land on an item that was just replaced
        string sig = string.Join("\n", alerts.Select(a => $"{a.Key}|{a.Title}|{a.Detail}|{a.Level}|{a.Page}"));
        if (sig != _alertSig) { _alertSig = sig; AlertList.ItemsSource = alerts.Count == 0 ? null : alerts; }
        AlertList.IsVisible = alerts.Count > 0;
        StatusPill.Background = Palette.Frozen(alerts.Count == 0 ? "#223A2A" : "#4A3A16");
        StatusDot.Fill = alerts.Count == 0 ? Palette.Good : Palette.Warn;
        StatusText.Text = alerts.Count == 0 ? "All good" : alerts.Count == 1 ? "1 issue" : $"{alerts.Count} issues";
    }

    /// <summary>The contract's commit figures are RAM in use plus used swap, against RAM plus all swap.</summary>
    internal static (long used, long total) SwapOf(MemoryStats m)
        => (Math.Max(0, m.Commit - m.InUse), Math.Max(0, m.CommitLimit - m.Total));

    static string FormatUptime(TimeSpan u)
        => u.TotalDays >= 1 ? $"{(int)u.TotalDays} d {u.Hours} h" : $"{u.Hours} h {u.Minutes} min";

    void SyncDrives(DriveStat[] drives)
    {
        while (_drives.Count > drives.Length) _drives.RemoveAt(_drives.Count - 1);
        while (_drives.Count < drives.Length) _drives.Add(new DriveRow());
        for (int i = 0; i < drives.Length; i++)
        {
            var d = drives[i]; var r = _drives[i];
            r.Letter = DriveRow.Short(d.Letter);
            r.Path = d.Letter;
            r.FreeText = d.Free >= 100L * 1073741824 ? $"{d.Free / 1073741824.0:0} GB free" : $"{d.Free / 1073741824.0:0.0} GB free";
            r.Used = d.Total == 0 ? 0 : 1.0 - (double)d.Free / d.Total;
            r.Fill = d.Low ? Palette.Bad : Palette.Accent;
            r.TextBrush = d.Low ? Palette.Bad : Palette.Muted;
        }
    }

    // ---- top memory apps -------------------------------------------------
    public void RefreshApps()
    {
        if (_refreshingApps) return;
        _refreshingApps = true; _lastAppsRefresh = DateTime.Now;
        Task.Run(() =>
        {
            try
            {
                var groups = _mon.RefreshGroups().Take(5).ToList();
                Dispatcher.UIThread.Post(() => AppRow.Sync(_apps, groups));
            }
            catch (Exception e) { Log.Write("flyout apps: " + e.Message); }
            finally { _refreshingApps = false; }
        });
    }

    void OnEndClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is AppRow r) { foreach (var o in _apps) o.Confirming = false; r.Confirming = true; }
    }
    void OnEndCancel(object? sender, RoutedEventArgs e) { if ((sender as Control)?.Tag is AppRow r) r.Confirming = false; }
    void OnEndConfirm(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is not AppRow r || r.Group == null) return;
        var g = r.Group;
        r.Confirming = false;
        Task.Run(() => { ProcessInsight.End(g); Thread.Sleep(600); }).ContinueWith(_ => Dispatcher.UIThread.Post(RefreshApps));
    }

    /// <summary>A click on an alert banner opens the page that explains it.</summary>
    void OnAlertClick(object? sender, PointerReleasedEventArgs e)
    {
        if ((sender as Control)?.Tag is not Alert a) return;
        e.Handled = true;
        Close();
        _openMain(a.Page);
    }

    void OnClose(object? sender, RoutedEventArgs e) => Close();
    void OnOpenMain(object? sender, RoutedEventArgs e) { Close(); _openMain(null); }
    void OnOpenSessions(object? sender, RoutedEventArgs e) { Close(); _openMain("sessions"); }
    void OnMemDetails(object? sender, RoutedEventArgs e) { Close(); _openMain("memory"); }
}
