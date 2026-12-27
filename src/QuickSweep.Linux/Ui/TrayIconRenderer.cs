using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace QuickSweep.Ui;

/// <summary>
/// "CPU over GPU" temperatures drawn into one icon, two pixels to a grid cell. The panel scales it to its own size, and it is exact
/// where that halves or keeps it: a 24 grid (48 px) for panels of 24 and 48 px, a 22 grid (44 px) on Plasma, whose tray icons are
/// 22 px. The digits are chunky and carry a dark outline, because a panel can be light or dark.
/// </summary>
internal static class TrayIconRenderer
{
    public static readonly int Grid = GridFor(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"));
    public static int Size => Grid * Cell;
    const int Cell = 2, DigitW = 9, Gap = 2;

    internal static int GridFor(string? desktop) => desktop?.Split(':').Contains("KDE") == true ? 22 : 24;

    // the 22 grid has one row less per digit: this row of each glyph is left out (a row that repeats, or nearly does)
    static readonly int[] ShortWithout = { 2, 3, 3, 2, 5, 2, 5, 4, 2, 2 };

    static readonly string[][] Glyphs =
    {
        new[] { "..#####..", ".#######.", "##.....##", "##.....##", "##.....##", "##.....##", "##.....##", "##.....##", ".#######.", "..#####.." }, // 0
        new[] { "....##...", "...###...", "..####...", "....##...", "....##...", "....##...", "....##...", "....##...", "..######.", "..######." }, // 1
        new[] { "..#####..", ".#######.", "##.....##", ".......##", "......##.", "....###..", "..###....", ".##......", "#########", "#########" }, // 2
        new[] { ".######..", "########.", ".......##", ".......##", "...#####.", "...#####.", ".......##", ".......##", "########.", ".######.." }, // 3
        new[] { ".....###.", "....####.", "...##.##.", "..##..##.", ".##...##.", "##....##.", "#########", "#########", "......##.", "......##." }, // 4
        new[] { ".#######.", ".#######.", ".##......", ".##......", ".######..", ".#######.", ".......##", "##.....##", ".#######.", "..#####.." }, // 5
        new[] { "...#####.", "..######.", ".##......", "##.####..", "########.", "##.....##", "##.....##", "##.....##", ".#######.", "..#####.." }, // 6
        new[] { "#########", "#########", ".......##", "......##.", ".....##..", ".....##..", "....##...", "....##...", "...##....", "...##...." }, // 7
        new[] { "..#####..", ".#######.", "##.....##", "##.....##", ".#######.", ".#######.", "##.....##", "##.....##", ".#######.", "..#####.." }, // 8
        new[] { "..#####..", ".#######.", "##.....##", "##.....##", "##.....##", ".########", "..####.##", "......##.", ".######..", ".#####..." }, // 9
    };
    static readonly string[] Dash = { ".........", ".........", ".........", ".........", "..#####..", "..#####..", ".........", ".........", ".........", "........." };

    static uint Color(double? t, double warm, double hot, double crit, bool gpu)
        => t == null ? 0x9CA3AFu : t >= crit ? 0xFF6B6Bu : t >= hot ? 0xFFA24Du : t >= warm ? 0xFFD24Au : gpu ? 0xA7F3C0u : 0xFFFFFFu;

    /// <summary>Premultiplied ARGB, row by row, <paramref name="grid"/> * 2 pixels square.</summary>
    internal static uint[] Pixels(double? cpu, double? gpu, int grid)
    {
        int digitH = (grid - 4) / 2, size = grid * Cell;     // 10 rows on the 24 grid, 9 on the 22 grid
        var lit = new uint[grid * grid];                     // 0xFFrrggbb where a digit is
        DrawRow(lit, grid, cpu, 1, digitH, Color(cpu, 70, 80, 90, false));      // a row of margin above and below for the outline
        DrawRow(lit, grid, gpu, grid - digitH - 1, digitH, Color(gpu, 65, 75, 83, true));
        var px = new uint[size * size];
        for (int y = 0; y < grid; y++)
            for (int x = 0; x < grid; x++)
            {
                uint v = lit[y * grid + x];
                if (v == 0 && NextToDigit(lit, grid, x, y)) v = 0xD00D0D10u;       // near-black at 82 %, premultiplied
                if (v == 0) continue;
                for (int sy = 0; sy < Cell; sy++)
                    for (int sx = 0; sx < Cell; sx++)
                        px[(y * Cell + sy) * size + x * Cell + sx] = v;
            }
        return px;
    }

    static bool NextToDigit(uint[] lit, int grid, int x, int y)
    {
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int ax = x + dx, ay = y + dy;
                if (ax >= 0 && ay >= 0 && ax < grid && ay < grid && lit[ay * grid + ax] != 0) return true;
            }
        return false;
    }

    static void DrawRow(uint[] lit, int grid, double? temp, int top, int digitH, uint rgb)
    {
        (string[] rows, int without)[] glyphs;
        if (temp == null) glyphs = new[] { (Dash, 0), (Dash, 0) };
        else
        {
            int v = (int)Math.Round(Math.Clamp(temp.Value, 0, 99));
            glyphs = (v >= 10 ? new[] { v / 10, v % 10 } : new[] { v }).Select(d => (Glyphs[d], ShortWithout[d])).ToArray();
        }
        int width = glyphs.Length * DigitW + (glyphs.Length - 1) * Gap;
        int left = (grid - width) / 2;
        for (int g = 0; g < glyphs.Length; g++)
            for (int y = 0; y < digitH; y++)
            {
                var (rows, without) = glyphs[g];
                var row = rows[digitH < rows.Length && y >= without ? y + 1 : y];
                for (int x = 0; x < DigitW; x++)
                    if (row[x] == '#') lit[(top + y) * grid + left + g * (DigitW + Gap) + x] = 0xFF000000u | rgb;
            }
    }

    public static WriteableBitmap Bitmap(double? cpu, double? gpu)
    {
        var px = Pixels(cpu, gpu, Grid);
        var bmp = new WriteableBitmap(new PixelSize(Size, Size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var fb = bmp.Lock();
        var row = new int[Size];
        for (int y = 0; y < Size; y++)
        {
            Buffer.BlockCopy(px, y * Size * 4, row, 0, Size * 4);
            Marshal.Copy(row, 0, fb.Address + y * fb.RowBytes, Size);
        }
        return bmp;
    }

    public static WindowIcon Icon(double? cpu, double? gpu)
    {
        using var bmp = Bitmap(cpu, gpu);
        return new WindowIcon(bmp);
    }
}
