using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using QuickSweep.Core;
using QuickSweep.Ui;

namespace QuickSweep;

public partial class App : Application
{
    public static SystemMonitor Mon { get; internal set; } = null!;
    internal static StartOptions Options = new();

    /// <summary>True while the session has something that shows tray icons.</summary>
    public static bool HasTray => (Current as App)?._bus.HasTrayHost ?? false;
    public static event Action? TrayChanged;

    readonly DesktopBus _bus = new();
    readonly List<PosixSignalRegistration> _signals = new();
    IClassicDesktopStyleApplicationLifetime? _desktop;
    TrayIcon? _tray;
    MainWindow? _main;
    FlyoutWindow? _flyout;
    bool _quitting;
    int _lastCpu = int.MinValue, _lastGpu = int.MinValue, _lastGpuLoad = int.MinValue;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // without a desktop lifetime this is the headless rendering of --shots or a test, which drives the windows itself
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) Run(desktop);
        base.OnFrameworkInitializationCompleted();
    }

    void Run(IClassicDesktopStyleApplicationLifetime desktop)
    {
        _desktop = desktop;
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.UnhandledException += (_, e) => { Log.Write("UI exception: " + e.Exception); e.Handled = true; };

        var settings = AppSettings.Load();
        Mon = new SystemMonitor(settings);
        Mon.Toast += (title, text, warn) => { Log.Write($"notification: {title}: {text}"); _ = _bus.NotifyAsync(title, text); };
        Mon.Sampled += OnSampled;
        StartModules(Mon);
        desktop.Exit += (_, _) => Stop();
        // logging out sends a signal: end properly, so the game flag and the socket are removed
        foreach (var signal in new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT, PosixSignal.SIGHUP })
            _signals.Add(PosixSignalRegistration.Create(signal, c => { c.Cancel = true; Quit(); }));
        Mon.Start();
        SingleInstance.Listen(key => Dispatcher.UIThread.Post(() => OpenMain(key.Length == 0 ? null : key)));
        CreateTray();
        Dispatcher.UIThread.Post(async () => await FirstWindowAsync());
    }

    internal static void StartModules(SystemMonitor monitor)
    {
        foreach (var m in Modules.All)
            try { m.Module.Start(monitor); }
            catch (Exception e) { Log.Write($"module '{m.Key}' failed to start: {e}"); }
    }

    internal static void StopModules()
    {
        foreach (var m in Modules.All)
            try { m.Module.Stop(); }
            catch (Exception e) { Log.Write($"module '{m.Key}' failed to stop: {e}"); }
    }

    void CreateTray()
    {
        var open = new NativeMenuItem("Open Quick Sweep");
        open.Click += (_, _) => OpenMain(null);
        var quit = new NativeMenuItem("Quit");
        quit.Click += (_, _) => Quit();
        var menu = new NativeMenu();
        menu.Add(open);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(quit);
        try
        {
            _tray = new TrayIcon { ToolTipText = "Quick Sweep starting...", Menu = menu, Icon = TrayIconRenderer.Icon(null, null) };
            _tray.Clicked += (_, _) => ToggleFlyout();
            TrayIcon.SetIcons(this, new TrayIcons { _tray });
        }
        catch (Exception e) { Log.Write("tray icon: " + e.Message); }
    }

    async Task FirstWindowAsync()
    {
        _bus.TrayChanged += () => Dispatcher.UIThread.Post(() => TrayChanged?.Invoke());
        await Task.WhenAny(_bus.StartAsync(), Task.Delay(3000));
        if (Options.Page != null || !Options.Background) { OpenMain(Options.Page); return; }
        // started at login: with a tray there is nothing to show, and the panel may still be starting
        for (int i = 0; i < 40 && !_bus.HasTrayHost && _main == null; i++) await Task.Delay(500);
        if (_bus.HasTrayHost || _main != null || _quitting || UiState.Load().KeepRunning) return;
        // no tray after all: never a process the user cannot find
        OpenMain(null);
        _main!.WindowState = WindowState.Minimized;
    }

    public void OpenMain(string? page)
    {
        if (_quitting) return;
        if (_main == null)
        {
            _main = new MainWindow(Mon);
            _main.Closed += (_, _) =>
            {
                _main = null;
                if (!_bus.HasTrayHost && !UiState.Load().KeepRunning) Quit();
                else Memory.Release();
            };
        }
        _main.Navigate(page ?? _main.Keys.First());
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
        Log.Write($"main window opened (page {page ?? "default"})");
    }

    void ToggleFlyout()
    {
        try
        {
            if (_flyout != null) { _flyout.Close(); return; }
            if ((DateTime.Now - FlyoutWindow.ClosedAt).TotalMilliseconds < 350) return;     // the click that closed it by taking the focus
            _flyout = new FlyoutWindow(Mon, OpenMain);
            _flyout.Closed += (_, _) => { _flyout = null; Memory.Release(); };
            _flyout.ShowNearTray();
        }
        catch (Exception e) { Log.Write("flyout: " + e); }
    }

    void OnSampled(Telemetry t)
    {
        int c = t.CpuTemp is double ct ? (int)Math.Round(ct) : -1;
        int g = t.Gpu is { TempC: double gp } ? (int)Math.Round(gp) : -1;
        // a GPU without a temperature sensor keeps "--" on the icon; its usage goes into the tooltip (updated in 5 % steps)
        int gl = g < 0 && t.Gpu is { Load: double load } ? (int)(load / 5) : -1;
        string gpuTip = g >= 0 ? g + " °C" : t.Gpu is { Load: double lv } ? $"{lv:0}% load (no temp sensor)" : "n/a";
        string tip = $"CPU {(c >= 0 ? c + " °C" : "n/a")}  ·  GPU {gpuTip}  ·  RAM {t.Mem.UsedPct:0}%";
        Dispatcher.UIThread.Post(() =>
        {
            if (_tray == null) return;
            if (c != _lastCpu || g != _lastGpu || gl != _lastGpuLoad)
            {
                _lastCpu = c; _lastGpu = g; _lastGpuLoad = gl;
                _tray.Icon = TrayIconRenderer.Icon(c >= 0 ? c : null, g >= 0 ? g : null);
                _tray.ToolTipText = tip;
            }
            TrayItemId.Pin(_tray);     // every time: the panel takes the item some time after the start
        }, DispatcherPriority.Background);
    }

    public static void Quit() => Dispatcher.UIThread.Post(() =>
    {
        if (Current is not App app || app._quitting) return;
        app._quitting = true;
        app._flyout?.Close();
        app._main?.Close();
        app._desktop?.Shutdown();
    });

    void Stop()
    {
        _quitting = true;
        StopModules();
        try { Mon.Dispose(); } catch (Exception e) { Log.Write("exit: " + e.Message); }
        try { if (_tray != null) { _tray.IsVisible = false; _tray.Dispose(); } } catch { }
        SingleInstance.Release();
        _bus.Dispose();
        foreach (var s in _signals) s.Dispose();
    }
}
