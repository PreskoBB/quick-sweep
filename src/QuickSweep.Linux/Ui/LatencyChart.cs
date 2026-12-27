using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using QuickSweep.Core;

namespace QuickSweep.Ui;

/// <summary>
/// Latency line with a spike threshold, red marks for lost packets, up-arrows for replies above the chart, and a hover
/// readout (time and true latency of the nearest sample) that is drawn inside the chart so it can never leave the card.
/// </summary>
public sealed class LatencyChart : Control
{
    static readonly Typeface Face = new("fonts:Inter#Inter");
    static readonly IBrush TipBg = Palette.Frozen("#2A2C34"), TipBorder = Palette.Frozen("#4A4E5A"), MarkerBrush = Palette.Frozen("#80F2F2F5");
    static readonly Pen MarkerPen = new(MarkerBrush, 1), TipPen = new(TipBorder, 1), DotRing = new(Palette.Frozen("#F2F2F5"), 1.6);

    IReadOnlyList<DateTime> _t = Array.Empty<DateTime>();
    IReadOnlyList<double?> _v = Array.Empty<double?>();
    (IReadOnlyList<DateTime>, IReadOnlyList<double?>)? _held;   // newer data that arrived while the pointer was on the chart
    int _hover = -1;
    bool _pinned;

    /// <summary>Index of the sample under the pointer (or the demo pin); -1 when none.</summary>
    public int HoverIndex => _hover;

    /// <summary>Replaces the data. While the pointer is on the chart the new data is held back, so the point being read stays put until the pointer leaves.</summary>
    public void SetData(IReadOnlyList<DateTime> times, IReadOnlyList<double?> values)
    {
        if (_hover >= 0) { _held = (times, values); return; }
        _t = times; _v = values; InvalidateVisual();
    }

    /// <summary>Screenshots: shows the readout for a sample as if the pointer were on it.</summary>
    public void PinHover(int index) { _pinned = true; SetHover(index >= 0 && index < _v.Count ? index : -1); }
    public int IndexOfMax() { int best = -1; double m = -1; for (int i = 0; i < _v.Count; i++) if (_v[i] is double d && d > m) { m = d; best = i; } return best; }
    public int IndexOfFirstLost() { for (int i = 0; i < _v.Count; i++) if (_v[i] == null) return i; return -1; }

    void SetHover(int i)
    {
        if (i == _hover) return;           // same sample: no redraw, so no flicker
        _hover = i;
        if (i < 0 && _held is { } h) { _t = h.Item1; _v = h.Item2; _held = null; }
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_pinned) SetHover(PingReport.NearestIndex(e.GetPosition(this).X, Bounds.Width, _v.Count));
    }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); if (!_pinned) SetHover(-1); }

    static FormattedText Text(string s, double size, IBrush b)
        => new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, b);

    public override void Render(DrawingContext dc)
    {
        double w = Bounds.Width, h = Bounds.Height;
        dc.DrawRectangle(Palette.Frozen("#1A1B20"), null, new Rect(0, 0, w, h), 6, 6);   // also what the pointer hits
        if (_v.Count < 2) return;
        double top = PingReport.Ceiling(_v);
        double Y(double ms) => h - 6 - Math.Min(ms, top) / top * (h - 12);
        double spikeY = Y(PingMonitor.SpikeMs);
        var dash = new Pen(Palette.Frozen("#5A4A1E"), 1) { DashStyle = DashStyle.Dash };
        dc.DrawLine(dash, new Point(0, spikeY), new Point(w, spikeY));
        dc.DrawText(Text("100 ms", 10, Palette.Frozen("#8A7A44")), new Point(6, spikeY - 13));
        int n = _v.Count;
        double dx = w / (n - 1);
        var geo = new StreamGeometry();
        using (var c = geo.Open())
        {
            bool open = false;
            for (int i = 0; i < n; i++)
            {
                if (_v[i] is not double ms) { if (open) c.EndFigure(false); open = false; continue; }
                var p = new Point(i * dx, Y(ms));
                if (!open) { c.BeginFigure(p, false); open = true; } else c.LineTo(p);
            }
            if (open) c.EndFigure(false);
        }
        dc.DrawGeometry(null, new Pen(Palette.Accent, 1.6) { LineJoin = PenLineJoin.Round }, geo);
        double lastLabelRight = -100;
        for (int i = 0; i < n; i++)
        {
            double x = i * dx;
            if (_v[i] is double ms)
            {
                if (PingReport.IsClipped(ms, top))
                {
                    // above the chart: an up-arrow at the top edge and the real value beside it
                    var tri = new StreamGeometry();
                    using (var c = tri.Open()) { c.BeginFigure(new Point(x, 1.5), true); c.LineTo(new Point(x + 4.5, 9)); c.LineTo(new Point(x - 4.5, 9)); c.EndFigure(true); }
                    dc.DrawGeometry(Palette.Bad, null, tri);
                    var lab = Text(PingReport.Ms(ms), 10, Palette.Bad);
                    double lx = x + 7 + lab.Width > w - 2 ? x - 7 - lab.Width : x + 7;
                    if (lx > lastLabelRight + 4 && lx >= 2) { dc.DrawText(lab, new Point(lx, -0.5)); lastLabelRight = lx + lab.Width; }
                }
                else if (ms >= PingMonitor.SpikeMs) dc.DrawEllipse(Palette.Warn, null, new Point(x, Y(ms)), 2.6, 2.6);
            }
            else dc.DrawRectangle(Palette.Bad, null, new Rect(x - 1.5, h - 10, 3, 8));
        }
        if (_hover >= 0 && _hover < n && _hover < _t.Count) DrawHover(dc, _hover, dx * _hover, w, h, top, Y);
    }

    void DrawHover(DrawingContext dc, int i, double x, double w, double h, double top, Func<double, double> Y)
    {
        dc.DrawLine(MarkerPen, new Point(x, 0), new Point(x, h));
        double? ms = _v[i];
        double dotY = ms is double m ? Y(m) : h - 6;
        if (ms is double mm && PingReport.IsClipped(mm, top)) dotY = 15;      // just under the arrow
        dc.DrawEllipse(ms == null ? Palette.Bad : ms >= PingMonitor.SpikeMs ? Palette.Warn : Palette.Accent, DotRing, new Point(x, dotY), 4.2, 4.2);

        var lines = PingReport.Tooltip(_t[i], ms, top);
        var ft = lines.Select((l, k) => Text(l, k == 0 ? 12 : 10.5, k == 0 ? Palette.Text : Palette.Muted)).ToList();
        double tw = ft.Max(f => f.Width) + 16, th = ft.Sum(f => f.Height) + 10;
        double bx = x + 12 + tw <= w - 3 ? x + 12 : x - 12 - tw;                          // beside the marker, flipped at the right edge
        bx = Math.Clamp(bx, 3, Math.Max(3, w - tw - 3));
        double by = Math.Clamp(dotY - th / 2, 3, Math.Max(3, h - th - 3));
        dc.DrawRectangle(TipBg, TipPen, new Rect(bx, by, tw, th), 5, 5);
        double ty = by + 5;
        foreach (var f in ft) { dc.DrawText(f, new Point(bx + 8, ty)); ty += f.Height; }
    }
}
