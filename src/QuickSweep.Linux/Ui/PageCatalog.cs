using Avalonia.Controls;
using QuickSweep.Core;

namespace QuickSweep.Ui;

/// <summary>Every page of the main window, in navigation order.</summary>
internal static class PageCatalog
{
    public static List<(string key, string title, Func<Control> create)> All(SystemMonitor mon)
    {
        var pages = BuiltIn(mon);
        pages.InsertRange(pages.Count - 1, Modules.All.Select(m => (m.Key, m.Title, (Func<Control>)(() => Modules.CreatePage(m)))));   // above Settings
        return pages;
    }

    internal static List<(string key, string title, Func<Control> create)> BuiltIn(SystemMonitor mon) => new()
    {
        ("sessions", "Sessions", () => new SessionsPage(mon)),
        ("memory", "Memory", () => new MemoryPage(mon)),
        ("startup", "Startup apps", () => new StartupPage(mon)),
        ("disk", "Disk cleaner", () => new DiskPage(mon)),
        ("health", "Drive health", () => new HealthPage(mon)),
        ("network", "Network", () => new NetworkPage(mon)),
        ("settings", "Settings", () => new SettingsPage(mon)),
    };
}
