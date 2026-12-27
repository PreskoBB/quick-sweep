using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using QuickSweep.Core;

namespace QuickSweep.Ui;

public sealed class StartupRow : Observable
{
    public StartupEntry Entry { get; }
    bool _enabled;
    public StartupRow(StartupEntry e) { Entry = e; _enabled = e.Enabled; }
    public string Name => Entry.Name;
    public string Command => Entry.Command;
    public string? IconName => Entry.Icon;
    public string Sub => string.IsNullOrEmpty(Entry.Publisher) ? Entry.Source : $"{Entry.Source}  ·  {Entry.Publisher}";
    public string RamText => Entry.ProcessCount == 0 ? "not running" : Palette.Bytes(Entry.RamBytes);
    public bool Running => Entry.ProcessCount > 0;
    public bool CanChange => Entry.CanChange;
    public string SwitchTip => !Entry.CanChange ? "This entry cannot be changed here" : Enabled ? "Starts when you sign in" : "Will not start when you sign in";
    public bool Enabled { get => _enabled; set { if (Set(ref _enabled, value)) { Raise(nameof(Fade)); Raise(nameof(SwitchTip)); } } }
    public double Fade => _enabled ? 1.0 : 0.55;
}

public partial class StartupPage : UserControl, IPage
{
    readonly SystemMonitor _mon;

    public StartupPage() : this(App.Mon) { }
    public StartupPage(SystemMonitor mon) { InitializeComponent(); _mon = mon; }

    public void OnShown() => Load();
    public void OnHidden() { }

    void Load()
    {
        Task.Run(() =>
        {
            try
            {
                _mon.RefreshGroups();
                var entries = StartupManager.Load(_mon.LastProcs);
                Dispatcher.UIThread.Post(() => Apply(entries));
            }
            catch (Exception e)
            {
                Log.Write("startup page: " + e);
                Dispatcher.UIThread.Post(() => Footer.Text = "The list could not be read: " + e.Message);
            }
        });
    }

    void Apply(List<StartupEntry> entries)
    {
        var rows = entries.Select(e => new StartupRow(e)).ToList();
        List.ItemsSource = rows;
        UpdateSummary(rows);
        Footer.Text = rows.Any(r => !r.CanChange) ? "A greyed switch belongs to the system and cannot be changed from here." : "";
    }

    void UpdateSummary(List<StartupRow> rows)
    {
        long on = rows.Where(r => r.Enabled).Sum(r => r.Entry.RamBytes);
        long off = rows.Where(r => !r.Enabled).Sum(r => r.Entry.RamBytes);
        SumTitle.Text = Palette.Bytes(on);
        int enabled = rows.Count(r => r.Enabled);
        SumLine.Text = $"RAM used right now by the {enabled} startup app{(enabled == 1 ? " that is" : "s that are")} switched on" +
                       (rows.Count - enabled > 0 ? $"  ·  {rows.Count - enabled} switched off" + (off > 0 ? $" (still running now: {Palette.Bytes(off)}, gone after the next sign-in)" : "") : "") + ".";
    }

    void OnToggle(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox box || box.Tag is not StartupRow row) return;
        bool want = box.IsChecked == true;
        bool ok = false;
        try { ok = StartupManager.SetEnabled(row.Entry, want); }
        catch (Exception ex) { Log.Write("startup switch: " + ex.Message); }
        if (ok) row.Enabled = want;
        else { box.IsChecked = row.Enabled; Footer.Text = $"{row.Name} could not be changed. The log says why."; }
        if (List.ItemsSource is List<StartupRow> rows) UpdateSummary(rows);
    }
}
