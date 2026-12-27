using Avalonia.Controls;
using Avalonia.Interactivity;
using QuickSweep.Core;

namespace QuickSweep.Ui;

public partial class MainWindow : Window
{
    readonly List<(string key, string title, Func<Control> create)> _nav;
    readonly Dictionary<string, Control> _pages = new();
    Control? _current;

    public MainWindow() : this(App.Mon) { }     // for the XAML loader

    public MainWindow(SystemMonitor mon)
    {
        InitializeComponent();
        _nav = PageCatalog.All(mon);
        foreach (var n in _nav) AddNav(n.key, n.title);
        Closed += (_, _) => Tell(_current, false);
    }

    void AddNav(string key, string title)
    {
        var rb = new RadioButton { Content = title, Tag = key, GroupName = "nav" + GetHashCode() };
        rb.Theme = Themes.Get("NavItem");
        rb.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        // Navigate itself checks the button of the page it shows
        rb.IsCheckedChanged += (_, _) => { if (rb.IsChecked == true && (_current == null || _current != _pages.GetValueOrDefault(key))) Navigate(key); };
        NavPanel.Children.Add(rb);
    }

    public void Navigate(string key)
    {
        int i = Math.Max(0, _nav.FindIndex(n => n.key == key));
        var entry = _nav[i];
        Tell(_current, false);
        if (!_pages.TryGetValue(entry.key, out var page)) _pages[entry.key] = page = Create(entry.title, entry.create);
        PageHost.Content = page;
        _current = page;
        foreach (var r in NavPanel.Children.OfType<RadioButton>())
            if ((string?)r.Tag == entry.key && r.IsChecked != true) r.IsChecked = true;
        Tell(page, true);
    }

    static Control Create(string title, Func<Control> create)
    {
        try { return create(); }
        catch (Exception e)
        {
            Log.Write($"the page '{title}' could not be opened: {e}");
            return new TextBlock { Text = $"{title} could not be opened. The log says why.\n\n{e.Message}", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Avalonia.Thickness(28) };
        }
    }

    /// <summary>A page that fails here (one of a module, say) is logged; it must not stop the window from closing or showing another page.</summary>
    internal static void Tell(Control? page, bool shown)
    {
        try { if (page is IPage p) { if (shown) p.OnShown(); else p.OnHidden(); } }
        catch (Exception e) { Log.Write($"{page!.GetType().Name} failed when it was {(shown ? "shown" : "hidden")}: {e}"); }
    }

    public Control? Current => _current;
    public IEnumerable<string> Keys => _nav.Select(n => n.key);
}
