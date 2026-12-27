using Avalonia.Controls;
using Avalonia.Interactivity;
using QuickSweep.Core;

namespace QuickSweep.Ui;

public partial class DiskPage : UserControl, IPage
{
    readonly SystemMonitor _mon;
    CleanerPanel? _clean;
    ExplorerPanel? _explore;

    public DiskPage() : this(App.Mon) { }

    public DiskPage(SystemMonitor mon)
    {
        InitializeComponent();
        _mon = mon;
        ShowTab();
    }

    public void OnShown() => ShowTab();     // OnHidden emptied the holder
    public void OnHidden() { _explore?.Release(); _explore = null; Host.Content = null; }

    // screenshot helpers (dev)
    public async Task DemoCleanAsync()
    {
        TabClean.IsChecked = true; ShowTab();
        await _clean!.ScanAsync();
        _clean.ExpandTop(3);
    }
    public async Task DemoExploreAsync()
    {
        TabExplore.IsChecked = true; ShowTab();
        await _explore!.ScanSelectedAsync();
    }

    public CleanConfirmWindow? SampleConfirm() => _clean?.SampleConfirm();

    void OnTab(object? sender, RoutedEventArgs e) => ShowTab();

    void ShowTab()
    {
        if (TabExplore.IsChecked == true) Host.Content = _explore ??= new ExplorerPanel();
        else Host.Content = _clean ??= new CleanerPanel(_mon);
    }
}
