using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace QuickSweep.Core;

/// <summary>What is mounted, from /proc/self/mountinfo.</summary>
internal static class Mounts
{
    /// <param name="Device">kernel name of the block device ("sda2", "dm-0") or the zfs pool</param>
    public sealed record Mount(string Point, string FsType, string Source, string Device);

    /// <summary>File systems that live on a disk of this computer. Network, memory, image and overlay file systems are not here.</summary>
    static readonly HashSet<string> DiskTypes = new(StringComparer.Ordinal)
    { "ext2", "ext3", "ext4", "btrfs", "xfs", "f2fs", "vfat", "msdos", "exfat", "ntfs", "ntfs3", "fuseblk", "jfs", "reiserfs", "nilfs2", "hfsplus", "hfs", "bcachefs", "zfs", "ufs" };

    /// <summary>Mounted disks, one per device: "/" first, then by mount point. Boot partitions, loop devices and removable media are left out.</summary>
    public static List<Mount> Drives()
    {
        var byDevice = new Dictionary<string, Mount>();
        foreach (var m in Parse(Host.ReadText("/proc/self/mountinfo")))
        {
            if (!DiskTypes.Contains(m.FsType)) continue;
            string device;
            if (m.FsType == "zfs") device = "zfs:" + m.Source.Split('/')[0];
            else
            {
                if (!m.Source.StartsWith("/dev/")) continue;
                device = DeviceName(m.Source);
                if (device.StartsWith("loop") || device.StartsWith("zram") || device.StartsWith("ram") || Removable(device)) continue;
            }
            var p = m.Point;
            if (p == "/boot" || p.StartsWith("/boot/") || p == "/efi" || p.StartsWith("/snap/") || p.StartsWith("/var/lib/snapd/") || p.StartsWith("/var/lib/docker")) continue;
            var found = m with { Device = device };
            if (!byDevice.TryGetValue(device, out var old) || Better(found, old)) byDevice[device] = found;
        }
        return byDevice.Values.OrderByDescending(m => m.Point == "/").ThenBy(m => m.Point, StringComparer.Ordinal).ToList();

        static bool Better(Mount a, Mount b) => a.Point == "/" || b.Point != "/" && (a.Point.Length < b.Point.Length);
    }

    public static IEnumerable<Mount> Parse(string? mountinfo)
    {
        if (mountinfo == null) yield break;
        foreach (var line in mountinfo.Split('\n'))
        {
            // id parent major:minor root mountpoint options [optional...] - fstype source superoptions
            int dash = line.IndexOf(" - ", StringComparison.Ordinal);
            if (dash < 0) continue;
            var left = line[..dash].Split(' ');
            var right = line[(dash + 3)..].Split(' ');
            if (left.Length < 5 || right.Length < 2) continue;
            yield return new Mount(Unescape(left[4]), right[0], Unescape(right[1]), "");
        }
    }

    /// <summary>mountinfo writes space, tab, newline and backslash as \040 \011 \012 \134.</summary>
    public static string Unescape(string s)
        => s.IndexOf('\\') < 0 ? s : Regex.Replace(s, @"\\([0-7]{3})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 8)).ToString());

    /// <summary>"/dev/mapper/fedora-root" is a link to "../dm-0": the kernel's name of the device.</summary>
    public static string DeviceName(string source) => Host.Leaf(Host.Link(source) ?? source);

    /// <summary>A card or a stick (a USB hard disk is not "removable").</summary>
    static bool Removable(string device) => Host.Read1($"/sys/class/block/{WholeDisk(device)}/removable") == "1";

    static readonly Regex Numbered = new(@"^((?:nvme\d+n\d+)|(?:mmcblk\d+)|(?:md\d+))p\d+$");
    static readonly Regex Lettered = new(@"^((?:s|h|v|xv)d[a-z]+)\d+$");

    /// <summary>"sda3" -> "sda", "nvme0n1p2" -> "nvme0n1"; anything else is itself.</summary>
    public static string WholeDisk(string device)
    {
        var m = Numbered.Match(device);
        if (m.Success) return m.Groups[1].Value;
        m = Lettered.Match(device);
        return m.Success ? m.Groups[1].Value : device;
    }

    /// <summary>The disks a device sits on, through LUKS, LVM and RAID.</summary>
    public static IEnumerable<string> Disks(string device, int depth = 0)
    {
        var slaves = depth < 6 ? Host.Entries($"/sys/class/block/{device}/slaves") : Array.Empty<string>();
        if (slaves.Length == 0) { yield return WholeDisk(device); yield break; }
        foreach (var s in slaves)
            foreach (var d in Disks(s, depth + 1))
                yield return d;
    }

    /// <summary>Volume labels by kernel device name, from /dev/disk/by-label.</summary>
    public static Dictionary<string, string> Labels()
    {
        var map = new Dictionary<string, string>();
        foreach (var name in Host.Entries("/dev/disk/by-label"))
            if (Host.Link("/dev/disk/by-label/" + name) is { } target)
                map[Host.Leaf(target)] = UdevUnescape(name);
        return map;
    }

    /// <summary>udev writes what a file name cannot hold as \x20.</summary>
    internal static string UdevUnescape(string s)
    {
        if (s.IndexOf('\\') < 0) return s;
        var bytes = new List<byte>();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 3 < s.Length && s[i + 1] == 'x' && byte.TryParse(s.AsSpan(i + 2, 2), NumberStyles.HexNumber, null, out var b)) { bytes.Add(b); i += 3; }
            else bytes.AddRange(Encoding.UTF8.GetBytes(s[i].ToString()));
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
