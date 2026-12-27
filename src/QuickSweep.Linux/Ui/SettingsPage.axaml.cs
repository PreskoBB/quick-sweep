using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using QuickSweep.Core;
using QuickSweep.Core.Cleaner;
using QuickSweep.Native;

namespace QuickSweep.Ui;

public partial class SettingsPage : UserControl, IPage
{
    const int MaxImportBytes = 256 * 1024;
    readonly SystemMonitor _mon;
    bool _loading;
    int _warnVersion;

    public SettingsPage() : this(App.Mon) { }

    public SettingsPage(SystemMonitor mon)
    {
        InitializeComponent();
        _mon = mon;
        LoadValues();
    }

    public void OnShown() { App.TrayChanged += OnTrayChanged; LoadValues(); }
    public void OnHidden() => App.TrayChanged -= OnTrayChanged;

    /// <summary>Screenshot helper.</summary>
    public void ScrollToEnd() => Scroller.ScrollToEnd();

    void OnTrayChanged() => Dispatcher.UIThread.Post(UpdateTrayText);

    static string Lines(IEnumerable<string> l) => string.Join("\n", l);
    static List<string> Split(string? s) =>
        (s ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    void LoadValues()
    {
        _loading = true;
        var s = _mon.Settings;
        SwNotify.IsChecked = s.NotifyAfterGame;
        SwAlerts.IsChecked = s.AlertsEnabled; SwPing.IsChecked = s.PingEnabled;
        SwLogin.IsChecked = !Demo.On && Autostart.IsOn;
        SwKeep.IsChecked = !Demo.On && UiState.Load().KeepRunning;
        TbCpu.Text = s.CpuAlertC.ToString(); TbGpu.Text = s.GpuAlertC.ToString(); TbSpace.Text = s.LowSpaceGb.ToString();
        TbPool.Text = s.PoolAlertGb.ToString("0.#"); TbPoolRam.Text = s.PoolPressureFreeRamGb.ToString("0.#"); TbPoolCommit.Text = s.PoolPressureCommitPct.ToString();
        TbGameFolders.Text = Lines(s.ExtraGameFolders);
        TbScan.Text = Lines(s.ExtraScanFolders.Select(f => f.ToString())); TbProtected.Text = Lines(s.ProtectedFolders);
        UpdateProtectedWarnings(s.ProtectedFolders);
        BuiltInProtected.Text = string.Join("\n", PathGuard.BuiltInProtection.Select(x => "•  " + x));
        UpdateTrayText();
        _loading = false;
    }

    /// <summary>The lines that depend on whether this desktop has a tray right now.</summary>
    void UpdateTrayText()
    {
        bool tray = Demo.On || App.HasTray;
        TrayNote.Text = tray ? "The tray icon keeps it running; this matters only where there is no tray."
            : "This desktop shows no tray icon. On GNOME, add the extension \"AppIndicator and KStatusNotifierItem Support\" and it appears.";
        TrayNote.Foreground = tray ? Palette.Frozen("#7E7F8C") : Palette.Warn;

        var version = typeof(SettingsPage).Assembly.GetName().Version?.ToString(3);
        if (Demo.On)
        {
            StatusBlock.Text = $"Version {version}\nRuns as: your user, never as root\nCPU sensor: ok (k10temp)\n" +
                               "GPU: RTX 3060 (NVIDIA, 12 GB)\nGPU temperature: NVML\nGPU usage: NVML\nGPU memory: NVML\nRouter for ping: found\nTray icon: shown\nState folder: ~/.local/state/quicksweep";
            return;
        }
        var cpu = _mon.Cpu;
        StatusBlock.Text =
            $"Version {version}\n" +
            "Runs as: your user, never as root\n" +
            $"CPU sensor: {cpu.Status}{(string.IsNullOrEmpty(cpu.SensorName) ? "" : " (" + cpu.SensorName + ")")}\n" +
            _mon.GpuMon.StatusText() + "\n" +
            $"Router for ping: {(string.IsNullOrEmpty(_mon.Ping.RouterAddress) ? "not found" : _mon.Ping.RouterAddress)}\n" +
            $"Tray icon: {(tray ? "shown" : "none on this desktop")}\n" +
            $"State folder: {Paths.Data}" + (Paths.Refused != null ? $"\nSTATE FOLDER REFUSED, settings and logs are off: {Paths.Refused}" : "");
    }

    void OnChanged(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = _mon.Settings;
        s.NotifyAfterGame = SwNotify.IsChecked == true;
        s.AlertsEnabled = SwAlerts.IsChecked == true; s.PingEnabled = SwPing.IsChecked == true;
        _mon.Ping.Enabled = s.PingEnabled;
        if (int.TryParse(TbCpu.Text, out int c) && c is >= 50 and <= 110) s.CpuAlertC = c;
        if (int.TryParse(TbGpu.Text, out int g) && g is >= 50 and <= 110) s.GpuAlertC = g;
        if (int.TryParse(TbSpace.Text, out int sp) && sp is >= 1 and <= 500) s.LowSpaceGb = sp;
        if (double.TryParse(TbPool.Text, out double pg) && pg is >= 1 and <= 64) s.PoolAlertGb = pg;
        if (double.TryParse(TbPoolRam.Text, out double pr) && pr is >= 0.2 and <= 64) s.PoolPressureFreeRamGb = pr;
        if (int.TryParse(TbPoolCommit.Text, out int pc) && pc is >= 50 and <= 100) s.PoolPressureCommitPct = pc;
        s.ExtraGameFolders = Split(TbGameFolders.Text);
        s.ExtraScanFolders = Split(TbScan.Text).Select(ScanFolder.Parse).OfType<ScanFolder>().ToList();
        s.ProtectedFolders = Split(TbProtected.Text);
        s.Save();
        UpdateProtectedWarnings(s.ProtectedFolders);
    }

    void OnStartAtLogin(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var error = Autostart.Set(SwLogin.IsChecked == true);
        LoginError.IsVisible = error != null;
        LoginError.Text = error ?? "";
        SwLogin.IsChecked = Autostart.IsOn;
    }

    void OnKeepRunning(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var state = UiState.Load();
        state.KeepRunning = SwKeep.IsChecked == true;
        state.Save();
    }

    /// <summary>Says, under the protected-folders box, which lines protect nothing or match no folder right now.</summary>
    void UpdateProtectedWarnings(IReadOnlyList<string> lines)
    {
        int version = ++_warnVersion;
        if (lines.Count == 0) { ProtectedWarn.IsVisible = false; return; }
        var copy = lines.ToList();
        Task.Run(() => copy.Select(l => (line: l, check: PathGuard.CheckUserPattern(l)))
                .Where(x => x.check.Error != null || x.check.Warning != null)
                .Select(x => x.check.Error != null ? $"Ignored, it protects nothing: {x.line}\n      {x.check.Error}" : $"Note: {x.line}\n      {x.check.Warning}")
                .ToList())
            .ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                if (version != _warnVersion || t.IsFaulted) return;
                ProtectedWarn.Text = string.Join("\n", t.Result);
                ProtectedWarn.IsVisible = t.Result.Count > 0;
            }));
    }

    async void OnExport(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } sp) return;
            var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export Quick Sweep settings", SuggestedFileName = "quicksweep-settings.json" });
            if (file?.TryGetLocalPath() is not { } path) return;
            File.WriteAllText(path, _mon.Settings.ToJson());
            ImportResult.Text = "Settings exported.";
        }
        catch (Exception ex) { ImportResult.Text = "Could not write the file: " + ex.Message; }
    }

    async void OnImport(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } sp) return;
            var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Import Quick Sweep settings", FileTypeFilter = new[] { new FilePickerFileType("JSON") { Patterns = new[] { "*.json" } } } });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) ImportFrom(path);
        }
        catch (Exception ex) { ImportResult.Text = "Could not import: " + ex.Message; }
    }

    /// <summary>Overlays the keys the file contains. Only values are taken (numbers, switches, lists); nothing in it is ever run.</summary>
    internal void ImportFrom(string path)
    {
        var read = SafeIo.TryReadSmall(path, MaxImportBytes, out var text, out var why);
        if (read != ReadResult.Ok) { ImportResult.Text = read == ReadResult.Missing ? "That file is not there." : "Could not read the file: " + why; return; }
        int n = AppSettings.Import(_mon.Settings, text, out var merged);
        if (n < 0) { ImportResult.Text = "That file is not a Quick Sweep settings file."; return; }
        _mon.Settings.CopyFrom(merged);
        _mon.Settings.Save();
        _mon.Ping.Enabled = _mon.Settings.PingEnabled;
        LoadValues();
        ImportResult.Text = $"Imported {n} setting{(n == 1 ? "" : "s")} from the file. Keys that were not in the file kept their value.";
    }

    void OnOpenData(object? sender, RoutedEventArgs e) => Desktop.Open(Paths.Data);
    void OnQuit(object? sender, RoutedEventArgs e) => App.Quit();
}
