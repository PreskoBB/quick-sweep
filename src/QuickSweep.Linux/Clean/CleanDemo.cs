namespace QuickSweep.Core.Cleaner;

/// <summary>--shots --demo: neutral sample data for the cleaner pages, never this computer's folders.</summary>
internal static class CleanDemo
{
    public static List<CategoryResult> Results()
    {
        var cats = Categories.All().ToDictionary(c => c.Id);
        CategoryResult R(string id, params (string name, double gb, int days)[] items) => new()
        {
            Category = cats[id],
            Items = items.Select(i => new CleanItem
            {
                Category = id, Path = "/home/user/.cache/" + i.name, Display = i.name, IsDirectory = true,
                Bytes = (long)(i.gb * (1L << 30)), Files = 100, Newest = DateTime.UtcNow.AddDays(-i.days), Mode = cats[id].Mode,
                Denied = cats[id].ManagedByWindows ? "needs your password: copy the command" : null
            }).ToList()
        };
        return new()
        {
            R("browser-cache", ("Firefox (default)", 1.4, 12), ("Chromium Default: Cache", 0.6, 30)),
            R("dev-caches", ("pip cache", 3.2, 40), ("npm cache", 1.8, 21), ("uv cache/archive-v0", 1.1, 9)),
            R("shader-caches", ("Steam shader cache/620", 2.3, 15), ("Mesa shader cache", 0.4, 8)),
            R("thumbnails", ("Thumbnails", 0.3, 11)),
            R("trash", ("Trash/old-export.zip", 4.1, 25)),
            R("dnf-cache", ("dnf package cache (/var/cache/libdnf5)", 1.9, 3)),
        };
    }
}
