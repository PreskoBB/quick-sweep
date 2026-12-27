using System.Text;

namespace QuickSweep.Native;

public enum ReadResult { Ok, Missing, Rejected }

/// <summary>
/// Small state files. A link is never followed: neither the file nor the folder that holds it. Folders higher up are the user's own
/// layout (on Fedora Atomic /home is a link). Reads are size capped, writes go to a temporary file that is flushed and renamed
/// over the old one, new files are 0600.
/// </summary>
public static class SafeIo
{
    /// <summary>A handle on the folder that holds <paramref name="path"/>.</summary>
    static int OpenParent(string path, out byte[] name, out string why)
    {
        why = ""; name = Array.Empty<byte>();
        string full;
        try { full = Path.GetFullPath(path); } catch (Exception e) { why = e.Message; return -LinuxFs.EINVAL; }
        var dir = Path.GetDirectoryName(full);
        var file = Path.GetFileName(full);
        if (string.IsNullOrEmpty(dir) || file.Length == 0) { why = "not a file path"; return -LinuxFs.EINVAL; }
        name = FsName.ToBytes(file);
        int fd = LinuxFs.Open(dir, LinuxFs.O_PATH | LinuxFs.O_DIRECTORY | LinuxFs.O_NOFOLLOW);
        if (fd < 0) why = fd == -LinuxFs.ENOENT ? "the folder does not exist" : "folder " + LinuxFs.Explain(fd);
        return fd;
    }

    public static ReadResult TryReadSmall(string path, int maxBytes, out string text, out string why)
    {
        text = "";
        var r = TryReadBytes(path, maxBytes, out var data, out why);
        if (r == ReadResult.Ok) text = Decode(data, data.Length);
        return r;
    }

    public static ReadResult TryReadBytes(string path, int maxBytes, out byte[] data, out string why)
    {
        data = Array.Empty<byte>();
        int dir = OpenParent(path, out var name, out why);
        if (dir == -LinuxFs.ENOENT) { why = ""; return ReadResult.Missing; }
        if (dir < 0) return ReadResult.Rejected;
        int fd = -1;
        try
        {
            // O_NONBLOCK: a pipe in place of the file must not hang the program
            fd = LinuxFs.OpenAt(dir, name, LinuxFs.O_RDONLY | LinuxFs.O_NOFOLLOW | LinuxFs.O_NONBLOCK);
            if (fd == -LinuxFs.ENOENT) return ReadResult.Missing;
            if (fd < 0) { why = fd == -LinuxFs.ELOOP ? "is a link" : LinuxFs.Explain(fd); return ReadResult.Rejected; }
            if (LinuxFs.StatFd(fd, out var st) != 0 || !st.IsFile) { why = "is not a plain file"; return ReadResult.Rejected; }
            if (st.Size > maxBytes) { why = $"larger than {maxBytes} bytes"; return ReadResult.Rejected; }
            var buf = new byte[(int)Math.Min(maxBytes, Math.Max(st.Size, 4096)) + 1];
            int got = LinuxFs.Read(fd, buf);
            if (got < 0) { why = LinuxFs.Explain(got); return ReadResult.Rejected; }
            if (got > maxBytes) { why = $"larger than {maxBytes} bytes"; return ReadResult.Rejected; }
            data = buf[..got];
            return ReadResult.Ok;
        }
        finally { LinuxFs.Close(fd); LinuxFs.Close(dir); }
    }

    /// <summary>Text with the byte-order mark removed.</summary>
    public static string Decode(byte[] buf, int count)
    {
        if (count >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF) return Encoding.UTF8.GetString(buf, 3, count - 3);
        if (count >= 2 && buf[0] == 0xFF && buf[1] == 0xFE) return Encoding.Unicode.GetString(buf, 2, count - 2);
        if (count >= 2 && buf[0] == 0xFE && buf[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(buf, 2, count - 2);
        return Encoding.UTF8.GetString(buf, 0, count);
    }

    public static bool TryWriteText(string path, string text, bool append, out string why)
    {
        int dir = OpenParent(path, out var name, out why);
        if (dir < 0) return false;
        try
        {
            var bytes = new UTF8Encoding(false).GetBytes(text);
            int there = LinuxFs.StatAt(dir, name, out var old);
            if (there == 0 && !old.IsFile) { why = old.IsLink ? "is a link" : "is not a plain file"; return false; }
            return append ? Append(dir, name, bytes, out why) : Replace(dir, name, bytes, out why);
        }
        finally { LinuxFs.Close(dir); }
    }

    static bool Append(int dir, byte[] name, byte[] bytes, out string why)
    {
        why = "";
        int fd = LinuxFs.OpenAt(dir, name, LinuxFs.O_WRONLY | LinuxFs.O_APPEND | LinuxFs.O_CREAT | LinuxFs.O_NOFOLLOW | LinuxFs.O_NONBLOCK, 0x180 /* 0600 */);
        if (fd < 0) { why = fd == -LinuxFs.ELOOP ? "is a link" : LinuxFs.Explain(fd); return false; }
        try
        {
            if (LinuxFs.StatFd(fd, out var st) != 0 || !st.IsFile) { why = "is not a plain file"; return false; }
            if ((st.Mode & 0x1FF) != 0x180) LinuxFs.Chmod(fd, 0x180);
            int r = LinuxFs.Write(fd, bytes);
            if (r < 0) why = LinuxFs.Explain(r);
            return r == 0;
        }
        finally { LinuxFs.Close(fd); }
    }

    static bool Replace(int dir, byte[] name, byte[] bytes, out string why)
    {
        why = "";
        var temp = FsName.ToBytes($".{Environment.ProcessId}-{Guid.NewGuid():N}.new");
        int fd = LinuxFs.OpenAt(dir, temp, LinuxFs.O_WRONLY | LinuxFs.O_CREAT | LinuxFs.O_EXCL | LinuxFs.O_NOFOLLOW, 0x180 /* 0600 */);
        if (fd < 0) { why = LinuxFs.Explain(fd); return false; }
        int r = LinuxFs.Write(fd, bytes);
        if (r == 0) r = LinuxFs.Fsync(fd);
        LinuxFs.Close(fd);
        if (r == 0) r = LinuxFs.RenameAt(dir, temp, dir, name);
        if (r != 0)
        {
            why = LinuxFs.Explain(r);
            LinuxFs.UnlinkAt(dir, temp, false);
            return false;
        }
        Flush(dir);
        return true;
    }

    /// <summary>Makes a rename durable.</summary>
    static void Flush(int dirPath)
    {
        int fd = LinuxFs.OpenAt(dirPath, "."u8.ToArray(), LinuxFs.O_RDONLY | LinuxFs.O_DIRECTORY);
        if (fd >= 0) { LinuxFs.Fsync(fd); LinuxFs.Close(fd); }
    }

    /// <summary>Deletes a file. A link at the path is removed as the link itself.</summary>
    public static bool TryDelete(string path, out string why)
    {
        int dir = OpenParent(path, out var name, out why);
        if (dir == -LinuxFs.ENOENT) { why = ""; return true; }
        if (dir < 0) return false;
        try
        {
            int r = LinuxFs.UnlinkAt(dir, name, false);
            if (r == 0 || r == -LinuxFs.ENOENT) return true;
            why = r == -LinuxFs.EISDIR ? "is a folder" : LinuxFs.Explain(r);
            return false;
        }
        finally { LinuxFs.Close(dir); }
    }

    /// <summary>Renames a file over another in the same folder (log rotation, atomic save).</summary>
    public static bool TryReplace(string from, string to, out string why)
    {
        why = "";
        if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(from)), Path.GetDirectoryName(Path.GetFullPath(to)), StringComparison.Ordinal))
        { why = "different folders"; return false; }
        int dir = OpenParent(from, out var a, out why);
        if (dir < 0) return false;
        try
        {
            if (LinuxFs.StatAt(dir, a, out var st) != 0) { why = "source cannot be opened"; return false; }
            if (!st.IsFile) { why = "source is not a plain file"; return false; }
            int r = LinuxFs.RenameAt(dir, a, dir, FsName.ToBytes(Path.GetFileName(to)));
            if (r != 0) { why = LinuxFs.Explain(r); return false; }
            Flush(dir);
            return true;
        }
        finally { LinuxFs.Close(dir); }
    }

    public static long LengthOrZero(string path) => LinuxFs.LStat(path, out var st) == 0 && st.IsFile ? st.Size : 0;
}
