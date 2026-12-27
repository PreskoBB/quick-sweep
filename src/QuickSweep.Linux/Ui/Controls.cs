using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using QuickSweep.Core;

namespace QuickSweep.Ui;

public class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}

public static class Palette
{
    public static readonly IBrush Good = Frozen("#6CCB5F");
    public static readonly IBrush Warn = Frozen("#FFC83D");
    public static readonly IBrush Hot = Frozen("#FF9A4D");
    public static readonly IBrush Bad = Frozen("#FF6B6B");
    public static readonly IBrush Accent = Frozen("#60CDFF");
    public static readonly IBrush Muted = Frozen("#A6A6B0");
    public static readonly IBrush Text = Frozen("#F2F2F5");
    public static readonly IBrush Track = Frozen("#3A3A42");

    public static IImmutableSolidColorBrush Frozen(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));

    public static IBrush Heat(double? v, double warm, double hot, double crit)
        => v == null ? Muted : v >= crit ? Bad : v >= hot ? Hot : v >= warm ? Warn : Good;

    public static string Bytes(long b)
    {
        double g = b / 1073741824.0;
        if (g >= 100) return $"{g:0} GB";
        if (g >= 1) return $"{g:0.0} GB";
        return $"{b / 1048576.0:0} MB";
    }
}

/// <summary>A style of Theme.axaml by its key. Looked up in the application: a control that is not in a window yet cannot see it.</summary>
internal static class Themes
{
    public static ControlTheme Get(string key) => (ControlTheme)Application.Current!.FindResource(key)!;
}

/// <summary>Thin rounded progress bar drawn in one pass.</summary>
public sealed class BarMeter : Control
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<BarMeter, double>(nameof(Value));
    public static readonly StyledProperty<IBrush> FillProperty = AvaloniaProperty.Register<BarMeter, IBrush>(nameof(Fill), Palette.Accent);
    static BarMeter() => AffectsRender<BarMeter>(ValueProperty, FillProperty);

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public IBrush Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }

    public BarMeter() { Height = 6; MinHeight = 6; }

    public override void Render(DrawingContext dc)
    {
        double w = Bounds.Width, h = Bounds.Height, r = h / 2;
        dc.DrawRectangle(Palette.Track, null, new Rect(0, 0, w, h), r, r);
        double v = Math.Clamp(Value, 0, 1);
        if (v <= 0) return;
        dc.DrawRectangle(Fill, null, new Rect(0, 0, Math.Max(h, w * v), h), r, r);
    }
}

/// <summary>One horizontal bar split into coloured segments (physical memory breakdown).</summary>
public sealed class StackBar : Control
{
    IReadOnlyList<(double value, IBrush brush)> _seg = Array.Empty<(double, IBrush)>();
    public StackBar() { Height = 18; }
    public void SetSegments(IReadOnlyList<(double value, IBrush brush)> seg) { _seg = seg; InvalidateVisual(); }

    public override void Render(DrawingContext dc)
    {
        double w = Bounds.Width, h = Bounds.Height, total = _seg.Sum(s => Math.Max(0, s.value));
        dc.DrawRectangle(Palette.Track, null, new Rect(0, 0, w, h), 5, 5);
        if (total <= 0) return;
        using (dc.PushClip(new RoundedRect(new Rect(0, 0, w, h), 5)))
        {
            double x = 0;
            foreach (var (v, b) in _seg)
            {
                if (v <= 0) continue;
                double sw = w * v / total;
                dc.DrawRectangle(b, null, new Rect(x, 0, Math.Max(0, sw - 1.5), h));
                x += sw;
            }
        }
    }
}

/// <summary>Tiny line chart for a rolling series.</summary>
public sealed class Sparkline : Control
{
    public static readonly StyledProperty<IBrush> StrokeProperty = AvaloniaProperty.Register<Sparkline, IBrush>(nameof(Stroke), Palette.Accent);
    static Sparkline() => AffectsRender<Sparkline>(StrokeProperty);
    public IBrush Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public double Min { get; set; } = 20;
    public double Max { get; set; } = 100;
    IReadOnlyList<double>? _pts;

    public void SetData(IReadOnlyList<double> pts) { _pts = pts; InvalidateVisual(); }

    public override void Render(DrawingContext dc)
    {
        var p = _pts;
        double w = Bounds.Width, h = Bounds.Height;
        if (p == null || p.Count < 2 || w < 4) return;
        double lo = Math.Min(Min, p.Min()), hi = Math.Max(Max, p.Max());
        var geo = new StreamGeometry();
        using (var c = geo.Open())
        {
            for (int i = 0; i < p.Count; i++)
            {
                double x = w * i / (p.Count - 1);
                double y = h - (p[i] - lo) / (hi - lo) * (h - 2) - 1;
                if (i == 0) c.BeginFigure(new Point(x, y), false); else c.LineTo(new Point(x, y));
            }
            c.EndFigure(false);
        }
        dc.DrawGeometry(null, new Pen(Stroke, 1.6) { LineJoin = PenLineJoin.Round, LineCap = PenLineCap.Round }, geo);
    }
}

/// <summary>The icon of a program: the theme's PNG when there is one, else a rounded square with the first letter.</summary>
public sealed class AppIcon : Control
{
    public static readonly StyledProperty<string?> IconNameProperty = AvaloniaProperty.Register<AppIcon, string?>(nameof(IconName));
    public static readonly StyledProperty<string> LabelProperty = AvaloniaProperty.Register<AppIcon, string>(nameof(Label), "");
    static AppIcon() => AffectsRender<AppIcon>(IconNameProperty, LabelProperty);
    public string? IconName { get => GetValue(IconNameProperty); set => SetValue(IconNameProperty, value); }
    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    static readonly string[] Colors = { "#4C8DFF", "#7C5CFF", "#2FB38A", "#E0803A", "#D8587A", "#3FA7C9", "#8F9B3A", "#B0679E" };

    public override void Render(DrawingContext dc)
    {
        double s = Math.Min(Bounds.Width, Bounds.Height);
        if (s <= 0) return;
        if (AppIcons.Find(IconName) is { } image)
        {
            dc.DrawImage(image, new Rect(0, 0, s, s));
            return;
        }
        if (Label.Length == 0) return;
        int hash = 0; foreach (char ch in Label) hash = hash * 31 + ch;
        dc.DrawRectangle(Palette.Frozen(Colors[(hash & 0x7FFFFFFF) % Colors.Length]), null, new Rect(0, 0, s, s), s * 0.22, s * 0.22);
        var text = new FormattedText(Label[..1].ToUpperInvariant(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("fonts:Inter#Inter", FontStyle.Normal, FontWeight.SemiBold), s * 0.56, Brushes.White);
        dc.DrawText(text, new Point((s - text.Width) / 2, (s - text.Height) / 2));
    }
}
