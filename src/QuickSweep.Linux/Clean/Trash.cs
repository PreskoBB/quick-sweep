using System.Text;
using QuickSweep.Native;

namespace QuickSweep.Core.Cleaner;

/// <summary>
/// Moves a file or folder to the trash the way the freedesktop.org trash specification says, so the file manager can put it
/// back. Only ever a rename: nothing is copied and nothing is deleted. When there is no trash on the item's file system, the
/// move fails and the item stays.
/// </summary>
internal static class Trash
{
    const uint Private = 0x1C0;   // 0700

    /// <returns>null when it was moved, otherwise why not</returns>
    public static string? Move(int fromDir, byte[] name, string path, FsStat st, LinuxEnv env)
    {
        var home = env.Data + "/Trash";
        if (LinuxEnv.IsUnder(path, home)) return "it is already in the trash";
        Directory.CreateDirectory(env.Data, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var trash = home;
        var written = path;                      // the home trash records the full path
        var open = Open(home, env.Uid, out int files, out int info);
        if (open == null && !SameVolume(files, st))
        {
            // another file system: its own trash in its top folder, with paths relative to that folder
            LinuxFs.Close(files); LinuxFs.Close(info); files = info = -1;
            var top = TopOf(path, st);
            var shared = top + "/.Trash";
            trash = LinuxFs.LStat(shared, out var s) == 0 && s.IsDir && (s.Mode & 0x200) != 0 ? $"{shared}/{env.Uid}" : $"{top}/.Trash-{env.Uid}";
            written = path[(top == "/" ? 1 : top.Length + 1)..];
            open = Open(trash, env.Uid, out files, out info);
        }
        try
        {
            if (open != null) return $"there is no usable trash folder ({open})";
            if (!SameVolume(files, st)) return "it is on another file system without a trash folder";
            return Put(fromDir, name, written, files, info, env.Now());
        }
        finally { LinuxFs.Close(files); LinuxFs.Close(info); }
    }

    static bool SameVolume(int dir, FsStat st) => LinuxFs.StatFd(dir, out var there) == 0 && there.Dev == st.Dev;

    /// <summary>The highest folder above the item that is on the same file system.</summary>
    static string TopOf(string path, FsStat st)
    {
        var top = LinuxEnv.ParentOf(path);
        while (top != "/" && LinuxFs.LStat(LinuxEnv.ParentOf(top), out var up) == 0 && up.Dev == st.Dev) top = LinuxEnv.ParentOf(top);
        return top;
    }

    /// <summary>Makes (0700) and opens trash/files and trash/info: real folders of this user, no link anywhere on the way.</summary>
    static string? Open(string trash, uint uid, out int files, out int info)
    {
        files = info = -1;
        int parent = LinuxFs.OpenDirNoLinks(LinuxEnv.ParentOf(trash));
        if (parent < 0) return LinuxFs.Explain(parent);
        int root = -1;
        try
        {
            root = Child(parent, LinuxEnv.NameOf(trash), uid);
            if (root < 0) return LinuxFs.Explain(root);
            files = Child(root, "files", uid);
            info = Child(root, "info", uid);
            return files < 0 ? LinuxFs.Explain(files) : info < 0 ? LinuxFs.Explain(info) : null;
        }
        finally { LinuxFs.Close(parent); LinuxFs.Close(root); }
    }

    static int Child(int parent, string name, uint uid)
    {
        var bytes = FsName.ToBytes(name);
        LinuxFs.MkdirAt(parent, bytes, Private);
        int fd = LinuxFs.OpenAt(parent, bytes, LinuxFs.O_RDONLY | LinuxFs.O_DIRECTORY | LinuxFs.O_NOFOLLOW);
        if (fd >= 0 && (LinuxFs.StatFd(fd, out var st) != 0 || st.Uid != uid)) { LinuxFs.Close(fd); return -LinuxFs.EPERM; }
        return fd;
    }

    static string? Put(int fromDir, byte[] name, string written, int files, int info, DateTime now)
    {
        var content = Encoding.ASCII.GetBytes($"[Trash Info]\nPath={Encode(written)}\nDeletionDate={now.ToLocalTime():yyyy-MM-ddTHH:mm:ss}\n");
        for (int i = 1; i <= 1000; i++)
        {
            var suffix = i == 1 ? Array.Empty<byte>() : Encoding.ASCII.GetBytes("." + i);
            // a name may be 255 bytes; ".trashinfo" and the number must still fit
            var candidate = name.AsSpan(0, Math.Min(name.Length, 255 - 10 - suffix.Length)).ToArray().Concat(suffix).ToArray();
            var record = candidate.Concat(".trashinfo"u8.ToArray()).ToArray();
            // the record is made first and exclusively: it reserves the name
            int fd = LinuxFs.OpenAt(info, record, LinuxFs.O_WRONLY | LinuxFs.O_CREAT | LinuxFs.O_EXCL | LinuxFs.O_NOFOLLOW, 0x180);
            if (fd == -LinuxFs.EEXIST) continue;
            if (fd < 0) return "the trash cannot be written: " + LinuxFs.Explain(fd);
            int r = LinuxFs.Write(fd, content);
            LinuxFs.Close(fd);
            if (r == 0) r = LinuxFs.RenameAt(fromDir, name, files, candidate, noReplace: true);
            if (r == 0) return null;
            LinuxFs.UnlinkAt(info, record, false);
            if (r != -LinuxFs.EEXIST) return "it could not be moved to the trash: " + LinuxFs.Explain(r);
        }
        return "the trash already holds too many items of this name";
    }

    /// <summary>Percent encoding of the bytes of a path, "/" kept.</summary>
    internal static string Encode(string path)
    {
        var sb = new StringBuilder();
        foreach (byte b in FsName.ToBytes(path))
            if (char.IsAsciiLetterOrDigit((char)b) || b is (byte)'/' or (byte)'-' or (byte)'_' or (byte)'.' or (byte)'~') sb.Append((char)b);
            else sb.Append('%').Append(b.ToString("X2"));
        return sb.ToString();
    }

    /// <summary>Removes the record of an item of the home trash that has just been emptied.</summary>
    public static void Forget(string item, LinuxEnv env)
    {
        int info = LinuxFs.OpenDirNoLinks(env.Data + "/Trash/info");
        if (info < 0) return;
        LinuxFs.UnlinkAt(info, FsName.ToBytes(LinuxEnv.NameOf(item) + ".trashinfo"), false);
        LinuxFs.Close(info);
    }
}
