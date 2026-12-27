using System.Collections.Concurrent;
using QuickSweep.Native;

namespace QuickSweep.Core.Cleaner;

/// <summary>
/// The Linux side of the folder scan: one file system only (like du -x: other drives, btrfs subvolumes and mounts are left out,
/// /proc and /sys always), sizes are what the files take on the drive, a file with several names counts once, and names that are
/// not valid text still work.
/// </summary>
public static partial class DiskScanner
{
    /// <summary>"/" stays "/", "~" is the home folder, a trailing "/" goes, and a linked folder is scanned where it really is.</summary>
    static string TrimRoot(string root)
    {
        if (root == "~" || root.StartsWith("~/", StringComparison.Ordinal)) root = LinuxEnv.Current().Home + root[1..];
        var trimmed = root.TrimEnd('/') is { Length: > 0 } t ? t : "/";
        return LinuxFs.RealPath(trimmed) ?? trimmed;
    }

    static Func<string, IEnumerable<Row>> Lister(string root) => Lister(root, LinuxEnv.ReadMountPoints());

    static Func<string, IEnumerable<Row>> Lister(string root, IReadOnlySet<string> mounts)
    {
        static bool Virtual(string p) => LinuxEnv.IsUnder(p, "/proc") || LinuxEnv.IsUnder(p, "/sys");
        if (Virtual(root) || LinuxFs.Stat(root, out var top) != 0) return _ => Array.Empty<Row>();
        var counted = new ConcurrentDictionary<(ulong, ulong), byte>();

        IEnumerable<Row> List(string dir)
        {
            int fd = LinuxFs.Open(dir, LinuxFs.O_RDONLY | LinuxFs.O_DIRECTORY | (dir == root ? 0 : LinuxFs.O_NOFOLLOW));
            if (fd < 0) yield break;
            try
            {
                foreach (var bytes in LinuxFs.ReadDir(fd, out _) ?? new())
                {
                    if (LinuxFs.StatAt(fd, bytes, out var st) != 0) continue;
                    var name = FsName.FromBytes(bytes);
                    var full = LinuxEnv.Join(dir, name);
                    if (st.IsDir && (st.Dev != top.Dev || mounts.Contains(full) || Virtual(full))) continue;
                    long size = st.IsDir || (st.Nlink > 1 && !counted.TryAdd((st.Dev, st.Ino), 0)) ? 0 : st.DiskBytes;
                    yield return new Row(st.IsDir, st.IsLink, size, st.Written, name, st.IsDir ? full : null);
                }
            }
            finally { LinuxFs.Close(fd); }
        }
        return List;
    }
}
