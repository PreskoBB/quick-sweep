using Avalonia.Media.Imaging;
using QuickSweep.Core;

namespace QuickSweep.Ui;

/// <summary>A .desktop file's Icon= value as a picture. PNG only: a program with just an SVG icon gets the letter square.</summary>
public static class AppIcons
{
    static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.Ordinal);

    public static Bitmap? Find(string? icon)
    {
        if (Demo.On || string.IsNullOrEmpty(icon)) return null;
        if (Cache.TryGetValue(icon, out var cached)) return cached;
        Bitmap? found = null;
        try { found = Load(icon); }
        catch (Exception e) { Log.Write("icon lookup: " + e.Message); }
        return Cache[icon] = found;
    }

    static Bitmap? Load(string icon)
    {
        IEnumerable<string> Candidates()
        {
            if (icon.StartsWith('/')) { yield return icon; yield break; }
            if (icon.Contains('/')) yield break;
            var dirs = new[] { DesktopFile.DataHome, DesktopFile.DataHome + "/flatpak/exports/share" }
                .Concat(DesktopFile.DataDirs).Append("/var/lib/flatpak/exports/share");
            foreach (var dir in dirs)
            {
                foreach (var size in new[] { "48x48", "64x64", "32x32", "128x128", "256x256", "24x24" })
                    yield return Path.Combine(dir, "icons", "hicolor", size, "apps", icon + ".png");
                yield return Path.Combine(dir, "pixmaps", icon + ".png");
            }
        }
        foreach (var path in Candidates())
        {
            if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;
            // a regular file of a sane size only: the path comes out of a file anyone can write
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is <= 0 or > 4 * 1024 * 1024) continue;
            try { return new Bitmap(path); }
            catch { }
        }
        return null;
    }
}
