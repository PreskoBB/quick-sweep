using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using QuickSweep.Core.Cleaner;

namespace QuickSweep.Ui;

public sealed class ConfirmRow
{
    public string Path { get; set; } = "";
    public string Size { get; set; } = "";
    public string How { get; set; } = "";
    public string Note { get; set; } = "";
    public IBrush NoteBrush { get; set; } = Palette.Warn;
    public bool HasNote => Note.Length > 0;
}

/// <summary>The one gate before anything is deleted: lists the exact paths and the total, and asks for a typed DELETE.</summary>
public partial class CleanConfirmWindow : Window
{
    internal const string Phrase = "DELETE";
    readonly bool _needsTyped;
    public bool ForceRecycle => RecycleAll.IsChecked == true;

    public CleanConfirmWindow() : this(new(), true) { }     // for the XAML loader

    public CleanConfirmWindow(List<CleanItem> items, bool dryRun)
    {
        InitializeComponent();
        long total = items.Sum(i => i.Bytes);
        int recent = items.Count(i => i.Recent);
        int links = items.Count(i => i.IsLink || i.LinksInside > 0);
        int permanent = items.Count(i => i.Mode == DeleteMode.Permanent && !i.IsLink);
        _needsTyped = !dryRun;

        HeadText.Text = dryRun ? $"Dry run: {items.Count} item{(items.Count == 1 ? "" : "s")}, {Palette.Bytes(total)}"
                            : $"Delete {items.Count} item{(items.Count == 1 ? "" : "s")} ({Palette.Bytes(total)})?";
        Sub.Text = dryRun ? "Nothing will be deleted. This runs every safety check and writes what would happen to the log."
                          : "These exact paths will be removed. Anything that cannot be removed is skipped. Every action is logged.";
        var warn = new List<string>();
        if (recent > 0) warn.Add($"{recent} item(s) were modified in the last 7 days.");
        if (links > 0) warn.Add($"{links} item(s) contain or are symbolic links: only the link is removed, never what it points to.");
        if (permanent > 0 && !dryRun) warn.Add($"{permanent} item(s) are removed permanently unless you send everything to the Trash.");
        WarnBox.IsVisible = warn.Count > 0;
        WarnText.Text = string.Join("\n", warn);

        PathList.ItemsSource = items.OrderByDescending(i => i.Bytes).Select(i => new ConfirmRow
        {
            Path = i.Path, Size = Palette.Bytes(i.Bytes),
            How = i.IsLink ? "link only" : i.Mode == DeleteMode.Recycle ? "Trash" : "permanent",
            Note = i.Recent ? "modified in the last 7 days" : i.IsLink ? "link: the target is kept" : ""
        }).ToList();

        if (_needsTyped)
        {
            TypeBox.IsVisible = true;
            TypeLabel.Text = $"Type {Phrase} (capital letters) to enable the button.";
        }
        Confirm.Content = dryRun ? "Run dry run" : $"Delete {items.Count} item{(items.Count == 1 ? "" : "s")}";
        Confirm.Theme = Themes.Get(dryRun ? "AccentButton" : "DangerButton");
        Confirm.IsEnabled = !_needsTyped;
    }

    internal bool Allowed => !_needsTyped || TypeInput.Text == Phrase;
    void OnTypeChanged(object? sender, TextChangedEventArgs e) => Confirm.IsEnabled = Allowed;
    void OnConfirm(object? sender, RoutedEventArgs e) { if (Allowed) Close(true); }
    void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
