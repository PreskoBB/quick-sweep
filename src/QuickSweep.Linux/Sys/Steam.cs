using System.Text.RegularExpressions;

namespace QuickSweep.Core;

/// <summary>Steam's libraries (native, Flatpak and Snap) and the names in their appmanifest files.</summary>
internal static class Steam
{
    static readonly string[] Installs =
    {
        "/.steam/steam", "/.steam/root", "/.local/share/Steam", "/.steam/debian-installation",
        "/.var/app/com.valvesoftware.Steam/.local/share/Steam", "/.var/app/com.valvesoftware.Steam/data/Steam",
        "/.var/app/com.valvesoftware.Steam/.steam/steam", "/snap/steam/common/.local/share/Steam", "/snap/steam/common/.steam/steam"
    };

    static readonly object L = new();
    static List<string> _libraries = new();
    static Dictionary<string, string> _byAppId = new();
    static Dictionary<string, string> _byFolder = new(StringComparer.Ordinal);   // "<library>/steamapps/common/<dir>" -> name
    static DateTime _loaded = DateTime.MinValue;
    static int _version = -1;

    /// <summary>Folders that hold a steamapps folder.</summary>
    public static IReadOnlyList<string> Libraries { get { lock (L) { Load(false); return _libraries; } } }

    public static string? NameOfApp(string appId)
    {
        lock (L)
        {
            Load(false);
            if (!_byAppId.ContainsKey(appId)) Load(true);                    // installed since the last look
            return _byAppId.TryGetValue(appId, out var n) ? n : null;
        }
    }

    public static string? NameOfFolder(string steamappsCommonDir)
    {
        lock (L) { Load(false); return _byFolder.TryGetValue(steamappsCommonDir, out var n) ? n : null; }
    }

    static void Load(bool again)
    {
        var age = DateTime.UtcNow - _loaded;
        if (_version == Host.Version && age < TimeSpan.FromMinutes(again ? 0.5 : 5)) return;
        _version = Host.Version; _loaded = DateTime.UtcNow;

        var libraries = new List<string>();
        void Add(string dir)
        {
            dir = dir.TrimEnd('/');
            if (dir.Length > 0 && Host.DirExists(dir + "/steamapps") && !libraries.Contains(dir)) libraries.Add(dir);
        }
        foreach (var install in Installs)
        {
            var root = Host.Home + install;
            Add(root);
            foreach (var vdf in new[] { root + "/steamapps/libraryfolders.vdf", root + "/config/libraryfolders.vdf" })
                foreach (var path in LibraryPaths(Host.ReadText(vdf)))
                    Add(path);
        }

        var byId = new Dictionary<string, string>();
        var byFolder = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var lib in libraries)
            foreach (var f in Host.Files(lib + "/steamapps"))
            {
                if (!f.StartsWith("appmanifest_") || !f.EndsWith(".acf")) continue;
                var text = Host.ReadText(lib + "/steamapps/" + f, 262144);
                if (text == null) continue;
                string? id = Value(text, "appid"), name = Value(text, "name"), dir = Value(text, "installdir");
                if (name == null) continue;
                if (id != null) byId[id] = name;
                if (dir != null) byFolder[lib + "/steamapps/common/" + dir] = name;
            }
        _libraries = libraries; _byAppId = byId; _byFolder = byFolder;
    }

    /// <summary>Both formats of libraryfolders.vdf: "path" "..." and the old "1" "/path".</summary>
    internal static IEnumerable<string> LibraryPaths(string? vdf)
    {
        if (vdf == null) yield break;
        foreach (Match m in Regex.Matches(vdf, "^\\s*\"(?:path|\\d+)\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.Multiline))
        {
            var p = m.Groups[1].Value.Replace("\\\\", "\\").Replace("\\\"", "\"");
            if (p.StartsWith('/')) yield return p;
        }
    }

    static string? Value(string text, string key)
    {
        var m = Regex.Match(text, "\"" + key + "\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\") : null;
    }
}
