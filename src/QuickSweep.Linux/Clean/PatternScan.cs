using System.Text.RegularExpressions;
using QuickSweep.Native;

namespace QuickSweep.Core.Cleaner;

/// <summary>
/// Finds the folders that match a pattern such as <c>~/projects/*/build</c>. <c>*</c> and <c>?</c> work inside one folder name
/// (not on hidden names, unless the part starts with a dot), <c>**</c> stands for "any number of folders". Names are case
/// sensitive. Never follows links, and never goes into .git, node_modules, virtual environments or caches to find a match.
/// </summary>
public static class PatternScan
{
    public const int MaxMatches = 300;
    public const int MaxDepth = 8;
    const int MaxVisited = 60000;

    static readonly HashSet<string> SkipNames = new(StringComparer.Ordinal)
    { ".git", "node_modules", ".venv", "venv", "__pycache__", ".next", ".cache", "lost+found", ".snapshots" };

    /// <summary>~ and $HOME at the start mean the home folder.</summary>
    internal static string Fill(string text, LinuxEnv env)
    {
        foreach (var name in new[] { "~", "$HOME", "${HOME}" })
            if (text == name || text.StartsWith(name + "/", StringComparison.Ordinal))
                return env.Home + text[name.Length..];
        // the home folder named through a link (/home on Fedora Atomic) is written as where it really is
        if (env.HomeAsSet != env.Home && env.HomeAsSet.Length > 1 && LinuxEnv.IsUnder(text, env.HomeAsSet)) return env.Home + text[env.HomeAsSet.Length..];
        return text;
    }

    public static List<string> Expand(string pattern) => Matches(pattern, LinuxEnv.Current());

    internal static List<string> Matches(string pattern, LinuxEnv env)
    {
        var none = new List<string>();
        pattern = Fill(pattern.Trim(), env);
        if (!pattern.StartsWith('/')) return none;
        var segs = pattern.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // one part ("/data") would hand over a whole drive
        if (segs.Length < 2 || segs.Any(x => x is "." or "..") || segs[^1] == "**") return none;
        var level = new List<string> { "/" };
        int visited = 0;
        foreach (var seg in segs)
        {
            var next = new List<string>();
            if (seg == "**")
            {
                var stack = new Stack<(string dir, int depth)>();
                foreach (var d in level) { next.Add(d); stack.Push((d, 0)); }
                while (stack.Count > 0 && visited < MaxVisited)
                {
                    var (d, depth) = stack.Pop();
                    if (depth >= MaxDepth) continue;
                    foreach (var name in LinuxFs.ListNames(d))
                    {
                        if (SkipNames.Contains(name) || name.StartsWith('.')) continue;
                        var sub = LinuxEnv.Join(d, name);
                        if (!IsFolder(sub)) continue;
                        visited++; next.Add(sub); stack.Push((sub, depth + 1));
                    }
                }
            }
            else if (seg.IndexOfAny(new[] { '*', '?' }) >= 0)
            {
                var rx = new Regex("^" + Regex.Escape(seg).Replace(@"\*", ".*").Replace(@"\?", ".") + @"\z", RegexOptions.Singleline | RegexOptions.CultureInvariant);
                foreach (var dir in level)
                    foreach (var name in LinuxFs.ListNames(dir))
                        if ((!name.StartsWith('.') || seg.StartsWith('.')) && rx.IsMatch(name) && IsFolder(LinuxEnv.Join(dir, name)))
                            next.Add(LinuxEnv.Join(dir, name));
            }
            else
                foreach (var dir in level)
                    if (IsFolder(LinuxEnv.Join(dir, seg))) next.Add(LinuxEnv.Join(dir, seg));
            level = next;
            if (level.Count == 0) break;
        }
        return level.Distinct(StringComparer.Ordinal).Take(MaxMatches).ToList();
    }

    /// <summary>A folder itself, not a link to one.</summary>
    static bool IsFolder(string path) => LinuxFs.LStat(path, out var st) == 0 && st.IsDir;

    /// <summary>The part of a match from the first wildcard on, for the list (for example "app/build").</summary>
    public static string Tail(string pattern, string path)
    {
        var segs = pattern.Trim().Split('/', StringSplitOptions.RemoveEmptyEntries);
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        int wild = Array.FindIndex(segs, x => x.IndexOfAny(new[] { '*', '?' }) >= 0);
        if (wild < 0 || parts.Length == 0) return parts.Length > 0 ? parts[^1] : path;
        // the pattern and the match count from the same end: "~" stands for several folders
        int keep = segs.Length - wild;
        return string.Join('/', parts.Skip(Math.Max(0, parts.Length - keep)));
    }
}
