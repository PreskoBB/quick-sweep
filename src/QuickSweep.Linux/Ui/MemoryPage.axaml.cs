using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using QuickSweep.Core;

namespace QuickSweep.Ui;

public sealed class LegendRow
{
    public IBrush Dot { get; set; } = Palette.Accent;
    public string Name { get; set; } = "";
    public string Desc { get; set; } = "";
    public string Size { get; set; } = "";
}

public partial class MemoryPage : UserControl, IPage
{
    static readonly IBrush CApps = Palette.Frozen("#60CDFF"), CKernel = Palette.Frozen("#B48CFF"), CComp = Palette.Frozen("#4DD0C4"),
        COther = Palette.Frozen("#8393B0"), CMod = Palette.Frozen("#FFA24D"), CCache = Palette.Frozen("#5FB06E"), CFree = Palette.Frozen("#6A6B76");

    readonly SystemMonitor _mon;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly ObservableCollection<AppRow> _apps = new();
    bool _busy, _shown;

    public MemoryPage() : this(App.Mon) { }

    public MemoryPage(SystemMonitor mon)
    {
        InitializeComponent();
        _mon = mon;
        AppList.ItemsSource = _apps;
        _timer.Tick += (_, _) => Refresh();
    }

    public void OnShown() { _shown = true; _mon.PushFast(); _timer.Start(); Refresh(); }
    public void OnHidden() { if (!_shown) return; _shown = false; _timer.Stop(); _mon.PopFast(); }

    void Refresh()
    {
        if (_busy) return;
        _busy = true;
        Task.Run(() =>
        {
            try
            {
                var groups = _mon.RefreshGroups();
                var mem = _mon.Latest.Mem;
                Dispatcher.UIThread.Post(() => Apply(mem, groups));
            }
            catch (Exception e) { Log.Write("memory page: " + e.Message); }
            finally { _busy = false; }
        });
    }

    void Apply(MemoryStats m, List<AppGroup> groups)
    {
        long apps = groups.Sum(g => g.PrivateBytes);
        long kernel = m.KernelPool;
        long comp = m.Compressed;
        long other = Math.Max(0, m.InUse - apps - kernel - comp);

        PhysTotal.Text = $"{Palette.Bytes(m.Total)} installed";
        PhysBar.SetSegments(new (double, IBrush)[]
        {
            (apps, CApps), (kernel, CKernel), (comp, CComp), (other, COther), (m.Modified, CMod), (m.Standby, CCache), (m.Free, CFree)
        });
        Legend.ItemsSource = new List<LegendRow>
        {
            new() { Dot = CApps, Name = "Apps", Size = Palette.Bytes(apps), Desc = "The programs you run: the private and shared memory of their processes, added up per app." },
            new() { Dot = CKernel, Name = "Linux kernel", Size = Palette.Bytes(kernel), Desc = "What the kernel and drivers hold for themselves and cannot give back: slab, page tables and kernel stacks." },
            new() { Dot = CComp, Name = "Compressed (zram / zswap)", Size = Palette.Bytes(comp), Desc = "Idle memory squeezed in RAM instead of being written to disk. Already counted in use; it saves disk traffic." },
            new() { Dot = COther, Name = "Other in use", Size = Palette.Bytes(other), Desc = "Drivers, graphics buffers, shared libraries and whatever is not counted above." },
            new() { Dot = CMod, Name = "Modified", Size = Palette.Bytes(m.Modified), Desc = "Changed file data waiting to be written to disk. It turns into cache a moment later." },
            new() { Dot = CCache, Name = "Page cache", Size = Palette.Bytes(m.Standby), Desc = "Files read or written recently, kept in RAM for speed. Linux gives it back as soon as an app needs memory, so a large number here is healthy, not a problem." },
            new() { Dot = CFree, Name = "Free", Size = Palette.Bytes(m.Free), Desc = "Completely unused. Linux keeps this small on purpose because empty RAM does nothing." },
        };

        // available
        double availPct = m.Total > 0 ? 100.0 * m.Available / m.Total : 0;
        AvailText.Text = $"{Palette.Bytes(m.Available)} of {Palette.Bytes(m.Total)} ({availPct:0}%)";
        AvailBar.Value = availPct / 100;
        AvailBar.Fill = availPct < 8 ? Palette.Bad : availPct < 18 ? Palette.Warn : Palette.Accent;
        (AvailVerdict.Text, AvailVerdict.Foreground) = availPct < 8 ? ("Critical: the system is about to run short. Close something big.", Palette.Bad)
            : availPct < 18 ? ("Low: close something big before it gets worse.", Palette.Warn)
            : ("Healthy: programs can get plenty of memory.", Palette.Good);

        // swap
        var (used, total) = FlyoutWindow.SwapOf(m);
        SwapText.Text = total > 0 ? $"{Palette.Bytes(used)} of {Palette.Bytes(total)} in use" : "none on this system";
        SwapBar.IsVisible = total > 0;
        SwapBar.Value = total > 0 ? (double)used / total : 0;
        SwapBar.Fill = m.CommitPct > 90 ? Palette.Bad : m.CommitPct > 75 ? Palette.Warn : Palette.Accent;
        (SwapVerdict.Text, SwapVerdict.Foreground) = m.CommitPct > 90 ? ("Critical: RAM and swap are nearly full. Programs may be closed by the system.", Palette.Bad)
            : m.CommitPct > 75 ? ("High: close something big before the system starts to stall.", Palette.Warn)
            : ("Healthy: plenty of room before the limit.", Palette.Good);
        SwapNote.Text = (total > 0
                ? "Swap is disk space (or, with zram, compressed RAM) that takes over when RAM is short. "
                : "Without swap, only RAM can hold what programs use. ")
            + $"In use right now: {Palette.Bytes(m.Commit)} of {Palette.Bytes(m.CommitLimit)} RAM and swap together ({m.CommitPct:0}%).";

        AppRow.Sync(_apps, groups.Take(12).ToList());
    }

    void OnEndClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is AppRow r) { foreach (var o in _apps) o.Confirming = false; r.Confirming = true; }
    }
    void OnEndCancel(object? sender, RoutedEventArgs e) { if ((sender as Control)?.Tag is AppRow r) r.Confirming = false; }
    void OnEndConfirm(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is not AppRow r || r.Group == null) return;
        var g = r.Group; r.Confirming = false;
        Task.Run(() => { ProcessInsight.End(g); Thread.Sleep(600); }).ContinueWith(_ => Dispatcher.UIThread.Post(Refresh));
    }
}
