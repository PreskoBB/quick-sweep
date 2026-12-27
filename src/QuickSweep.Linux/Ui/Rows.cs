using Avalonia.Media;
using QuickSweep.Core;

namespace QuickSweep.Ui;

public sealed class DriveRow : Observable
{
    string _letter = "", _path = "", _freeText = ""; double _used; IBrush _fill = Palette.Accent, _textBrush = Palette.Muted;
    public string Letter { get => _letter; set => Set(ref _letter, value); }
    public string Path { get => _path; set => Set(ref _path, value); }
    public string FreeText { get => _freeText; set => Set(ref _freeText, value); }
    public double Used { get => _used; set => Set(ref _used, value); }
    public IBrush Fill { get => _fill; set => Set(ref _fill, value); }
    public IBrush TextBrush { get => _textBrush; set => Set(ref _textBrush, value); }

    /// <summary>A mount point in the narrow column: "/" and "/home" as they are, a long one by its last folder.</summary>
    public static string Short(string mount)
        => mount.Length <= 8 ? mount : "…/" + System.IO.Path.GetFileName(mount.TrimEnd('/'));
}

/// <summary>One app in the flyout and on the Memory page.</summary>
public sealed class AppRow : Observable
{
    string _name = "", _size = "", _count = "", _swap = ""; string? _icon; bool _confirm, _canEnd;
    public AppGroup? Group;
    public string Name { get => _name; set => Set(ref _name, value); }
    public string SizeText { get => _size; set => Set(ref _size, value); }
    public string CountText { get => _count; set => Set(ref _count, value); }
    public string SwapText { get => _swap; set => Set(ref _swap, value); }
    public string? IconName { get => _icon; set => Set(ref _icon, value); }
    public bool Confirming { get => _confirm; set { if (Set(ref _confirm, value)) { Raise(nameof(NotConfirming)); Raise(nameof(ConfirmText)); } } }
    public bool NotConfirming => !_confirm;
    public bool CanEnd { get => _canEnd; set => Set(ref _canEnd, value); }
    public string ConfirmText => Group == null ? "" : $"End {Group.Count} process{(Group.Count == 1 ? "" : "es")} of {Group.Name}?";

    /// <summary>Updates the rows in place (a row being confirmed stays while it is the same app).</summary>
    public static void Sync(System.Collections.ObjectModel.ObservableCollection<AppRow> rows, IReadOnlyList<AppGroup> groups)
    {
        while (rows.Count < groups.Count) rows.Add(new AppRow());
        while (rows.Count > groups.Count) rows.RemoveAt(rows.Count - 1);
        for (int i = 0; i < groups.Count; i++)
        {
            var g = groups[i]; var r = rows[i];
            if (r.Confirming && r.Group?.Key != g.Key) r.Confirming = false;
            r.Group = g;
            r.Name = g.Name;
            r.SizeText = Palette.Bytes(g.PrivateBytes);
            // Commit on Linux is the same memory plus what of it sits in swap
            r.SwapText = g.Commit - g.PrivateBytes >= 1024 * 1024 ? "+ " + Palette.Bytes(g.Commit - g.PrivateBytes) + " in swap" : "";
            r.CountText = g.Count == 1 ? "1 process" : $"{g.Count} processes";
            r.IconName = ProcessInsight.IconName(g);
            r.CanEnd = !g.Protected;
        }
    }
}
