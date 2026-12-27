using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using QuickSweep.Core;
using QuickSweep.Core.Cleaner;

namespace QuickSweep.Ui;

public sealed class ItemVm : INotifyPropertyChanged
{
    public CleanItem Item { get; }
    readonly bool _system;
    public ItemVm(CleanItem i, bool system) { _system = system; Item = i; i.PropertyChanged += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected))); }
    public bool Selected { get => Item.Selected; set => Item.Selected = value; }
    public bool Selectable => Item.Selectable;
    public string Display => Item.Display;
    public string PathTip => Item.Path;
    public string SizeText => Palette.Bytes(Item.Bytes);
    public string Flags => _system ? "needs your password" : Item.Denied != null ? "protected" : Item.IsLink ? "link" : Item.Recent ? "changed < 7 days ago" : Item.LinksInside > 0 ? $"{Item.LinksInside} link(s) skipped" : "";
    public IBrush FlagBrush => _system ? Palette.Muted : Item.Denied != null ? Palette.Bad : Item.Recent || Item.IsLink ? Palette.Warn : Palette.Muted;
    public string FlagTip => Item.Denied ?? (Item.IsLink ? "A symbolic link: only the link is removed, never what it points to." : Item.Recent ? "Modified in the last 7 days: not ticked automatically." : "Links inside are never followed.");
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class CategoryVm : INotifyPropertyChanged
{
    public CategoryResult Result { get; }
    public CleanCategory Cat => Result.Category;
    public List<ItemVm> Shown { get; }
    bool _expanded;
    public CategoryVm(CategoryResult r)
    {
        Result = r;
        Shown = r.Items.Take(40).Select(i => new ItemVm(i, r.Category.ManagedByWindows)).ToList();
        foreach (var i in r.Items) i.PropertyChanged += (_, _) => Raise(nameof(AllSelected));
    }
    void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    public string Title => Cat.Title;
    public string Sub => Result.Error != null ? "could not be scanned: " + Result.Error
        : Cat.ManagedByWindows ? $"{Result.Items.Count} location(s)" : $"{Result.Items.Count} item{(Result.Items.Count == 1 ? "" : "s")}" + (Result.Items.Any(i => i.Denied != null) ? $"  ·  {Result.Items.Count(i => i.Denied != null)} protected" : "");
    public string TotalText => Palette.Bytes(Result.TotalBytes);
    // "ManagedByWindows" on the shared model means: belongs to the system, we only report its size
    public string Badge => Cat.ManagedByWindows ? "System" : Cat.Mode == DeleteMode.Recycle ? "Trash" : "Delete";
    public IBrush BadgeBg => Palette.Frozen(Cat.ManagedByWindows ? "#2E3A52" : Cat.Mode == DeleteMode.Recycle ? "#2B3F2D" : "#3F3A2B");
    public IBrush BadgeFg => Cat.ManagedByWindows ? Palette.Accent : Cat.Mode == DeleteMode.Recycle ? Palette.Good : Palette.Warn;
    public string Command => Cat.Command;
    public bool HasCommand => Command.Length > 0;
    public string What => Cat.What;
    public string WhySafe => Cat.WhySafe;
    public string Regen => Cat.Regen;
    public string DeleteHow => Cat.ManagedByWindows ? "This needs your password, so Quick Sweep never does it: run the command in a terminal."
        : Cat.Mode == DeleteMode.Recycle ? "Goes to the Trash (you can take it back)."
        : Cat.AskFirst ? "Deleted for good: there is no taking it back. What cannot be removed is skipped."     // not a cache (the Trash, leftovers)
        : "Deleted for good (a cache: the Trash would only move it around on the same drive). What cannot be removed is skipped.";
    public bool CanSelect => !Cat.ManagedByWindows && Result.Items.Any(i => i.Selectable && !i.Recent);
    public bool AllSelected
    {
        get { var s = Result.Items.Where(i => i.Selectable && !i.Recent).ToList(); return s.Count > 0 && s.All(i => i.Selected); }
    }
    public bool Expanded { get => _expanded; set { _expanded = value; Raise(nameof(Expanded)); Raise(nameof(Arrow)); } }
    public Geometry? Arrow => Application.Current?.FindResource(_expanded ? "TriangleUp" : "TriangleDown") as Geometry;
    public string MoreText
    {
        get
        {
            int hidden = Result.Items.Count - Shown.Count;
            if (hidden <= 0) return "";
            long b = Result.Items.Skip(Shown.Count).Sum(i => i.Bytes);
            return $"+ {hidden} smaller item{(hidden == 1 ? "" : "s")} ({Palette.Bytes(b)}), included when you tick the whole category";
        }
    }
    public bool HasMore => Result.Items.Count > Shown.Count;
    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class CleanerPanel : UserControl
{
    readonly SystemMonitor _mon;
    List<CategoryVm> _cats = new();
    CancellationTokenSource? _cts;
    bool _busy;

    public CleanerPanel() : this(App.Mon) { }

    public CleanerPanel(SystemMonitor mon)
    {
        InitializeComponent();
        _mon = mon;
        DryRunSwitch.IsChecked = mon.Settings.CleanerDryRun;
        UpdateDryRunUi();
    }

    bool DryRun => DryRunSwitch.IsChecked == true;

    /// <summary>Screenshot helper: open the biggest categories.</summary>
    public void ExpandTop(int n)
    {
        foreach (var c in _cats.Where(c => !c.Cat.ManagedByWindows).OrderByDescending(c => c.Result.TotalBytes).Take(n)) c.Expanded = true;
        foreach (var c in _cats.Where(c => c.Cat.ManagedByWindows)) c.Expanded = true;
    }

    /// <summary>Screenshot helper: the confirmation as it looks for everything "Select all safe" would tick.</summary>
    public CleanConfirmWindow? SampleConfirm()
    {
        var items = _cats.Where(c => !c.Cat.ManagedByWindows && !c.Cat.AskFirst).SelectMany(c => c.Result.Items).Where(i => i.Selectable && !i.Recent).ToList();
        return items.Count == 0 ? null : new CleanConfirmWindow(items, false);
    }

    void UpdateDryRunUi()
    {
        CleanButton.Content = DryRun ? "Review (dry run)..." : "Review and clean...";
        CleanButton.Theme = Themes.Get(DryRun ? "AccentButton" : "DangerButton");
    }

    void OnDryRunChanged(object? sender, RoutedEventArgs e)
    {
        _mon.Settings.CleanerDryRun = DryRun;
        _mon.Settings.Save();
        UpdateDryRunUi();
    }

    async void OnScan(object? sender, RoutedEventArgs e)
    {
        if (_busy) { _cts?.Cancel(); return; }
        await ScanAsync();
    }

    public async Task ScanAsync()
    {
        _busy = true; ScanButton.Content = "Cancel";
        ResultCard.IsVisible = false;
        ScanStatus.Text = "Scanning...";
        ScanSub.IsVisible = true;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var progress = new Progress<string>(s => ScanSub.Text = s);
        try
        {
            var sw = Stopwatch.StartNew();
            var results = await Task.Run(() => CleanerEngine.ScanAll(new CleanContext(_mon.Settings), progress, token), token);
            _cats = results.Where(r => r.Items.Count > 0 || r.Error != null).Select(r => new CategoryVm(r)).ToList();
            foreach (var c in _cats)
                foreach (var i in c.Result.Items) i.PropertyChanged += (_, _) => UpdateSummary();
            CategoryList.ItemsSource = _cats;
            long total = results.Where(r => !r.Category.ManagedByWindows).Sum(r => r.TotalBytes);
            ScanStatus.Text = $"Scan finished in {sw.Elapsed.TotalSeconds:0} s. Nothing was changed.";
            SummaryCard.IsVisible = true;
            FoundText.Text = $"{Palette.Bytes(total)} can be cleaned";
            UpdateSummary();
        }
        catch (OperationCanceledException) { ScanStatus.Text = "Scan cancelled."; }
        catch (Exception ex) { ScanStatus.Text = "Scan failed: " + ex.Message; Log.Write("clean scan: " + ex); }
        finally { _busy = false; ScanButton.Content = "Scan"; ScanSub.IsVisible = false; }
    }

    IEnumerable<CleanItem> Selected() => _cats.Where(c => !c.Cat.ManagedByWindows).SelectMany(c => c.Result.Items).Where(i => i.Selected && i.Selectable);

    void UpdateSummary()
    {
        var sel = Selected().ToList();
        SelectedText.Text = sel.Count == 0 ? "Nothing ticked yet. Tick items, or use Select all safe."
            : $"{sel.Count} item{(sel.Count == 1 ? "" : "s")} ticked  ·  {Palette.Bytes(sel.Sum(i => i.Bytes))}";
        CleanButton.IsEnabled = sel.Count > 0 && ScanButton.IsEnabled;      // the scan button is off while a clean runs: never two at once
    }

    void OnSelectSafe(object? sender, RoutedEventArgs e)
    {
        foreach (var c in _cats.Where(c => !c.Cat.ManagedByWindows && !c.Cat.AskFirst))
            foreach (var i in c.Result.Items) i.Selected = i.Selectable && !i.Recent;
    }

    void OnClear(object? sender, RoutedEventArgs e)
    {
        foreach (var c in _cats) foreach (var i in c.Result.Items) i.Selected = false;
    }

    void OnCategoryCheck(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox box || box.Tag is not CategoryVm c) return;
        bool target = !c.AllSelected;
        foreach (var i in c.Result.Items.Where(i => i.Selectable && !i.Recent)) i.Selected = target;
        box.IsChecked = c.AllSelected;
    }

    void OnHeaderClick(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        if (e.Source is Visual v && v.FindAncestorOfType<CheckBox>(includeSelf: true) != null) return;
        if ((sender as Control)?.Tag is CategoryVm c) c.Expanded = !c.Expanded;
    }

    async void OnCopyCommand(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is not CategoryVm c || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try { await clipboard.SetTextAsync(c.Command); ScanStatus.Text = "Command copied."; }
        catch (Exception ex) { Log.Write("clipboard: " + ex.Message); }
    }

    async void OnClean(object? sender, RoutedEventArgs e)
    {
        var items = Selected().ToList();
        if (items.Count == 0 || TopLevel.GetTopLevel(this) is not Window owner) return;
        bool dry = DryRun;
        var dlg = new CleanConfirmWindow(items, dry);
        if (!await dlg.ShowDialog<bool>(owner)) return;

        CleanButton.IsEnabled = false; ScanButton.IsEnabled = false;
        ResultCard.IsVisible = true;
        ResultCard.Background = Palette.Frozen("#1F3340"); ResultCard.BorderBrush = Palette.Frozen("#2F5F7A");
        ResultTitle.Text = dry ? "Dry run in progress..." : "Cleaning...";
        ResultText.Text = "";
        var progress = new Progress<(int done, int total, string path)>(p => ResultText.Text = $"{p.done} of {p.total}  {p.path}");
        bool recycle = dlg.ForceRecycle;
        try
        {
            // the deleter reads from the saved settings whether this is a dry run
            _mon.Settings.CleanerDryRun = dry;
            _mon.Settings.Save();
            var results = await Task.Run(() => new Deleter(new CleanContext(_mon.Settings)).Run(items, recycle, progress, CancellationToken.None));
            long bytes = results.Where(r => r.Success).Sum(r => r.Bytes);
            int ok = results.Count(r => r.Success), bad = results.Count - ok;
            ResultTitle.Text = dry ? $"Dry run: would free {Palette.Bytes(bytes)} from {ok} item(s). Nothing was deleted." : $"Freed {Palette.Bytes(bytes)} from {ok} item(s)." + (bad > 0 ? $" {bad} could not be fully removed." : "");
            ResultText.Text = bad == 0 ? (dry ? "Turn off Dry run, tick the items again and confirm to really clean. Every action is logged." : "Every deletion is logged in deletions.log in the data folder.")
                : string.Join("\n", results.Where(r => !r.Success).Take(6).Select(r => $"{r.Path}: {r.Message}")) + (bad > 6 ? $"\n... and {bad - 6} more (see deletions.log)" : "");
            ResultCard.Background = Palette.Frozen(bad == 0 ? "#223A2A" : "#4A3A16"); ResultCard.BorderBrush = Palette.Frozen(bad == 0 ? "#2F5F3C" : "#6B5420");
            if (!dry) await ScanAsync();
        }
        catch (Exception ex) { ResultTitle.Text = "Clean failed: " + ex.Message; Log.Write("clean: " + ex); }
        finally { ScanButton.IsEnabled = true; UpdateSummary(); }
    }
}
