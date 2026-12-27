using System.Runtime.InteropServices;
using System.Text;

namespace QuickSweep.Native;

/// <summary>
/// A file name is bytes, not text. Names that are not valid UTF-8 keep each bad byte as a lone low surrogate (U+DC80 to U+DCFF),
/// so every path goes back to exactly the bytes it came from. Without this a delete could reach a different file.
/// </summary>
internal static class FsName
{
    public static string FromBytes(ReadOnlySpan<byte> bytes)
    {
        var sb = new StringBuilder(bytes.Length);
        Span<char> pair = stackalloc char[2];
        while (bytes.Length > 0)
        {
            var status = Rune.DecodeFromUtf8(bytes, out var rune, out int used);
            if (status == System.Buffers.OperationStatus.Done) sb.Append(pair[..rune.EncodeToUtf16(pair)]);
            else
            {
                used = Math.Max(1, used);
                for (int i = 0; i < used; i++) sb.Append((char)(0xDC00 + bytes[i]));
            }
            bytes = bytes[used..];
        }
        return sb.ToString();
    }

    public static byte[] ToBytes(string text)
    {
        var bytes = new List<byte>(text.Length + 8);
        Span<byte> utf8 = stackalloc byte[4];
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                int n = new Rune(c, text[++i]).EncodeToUtf8(utf8);
                for (int k = 0; k < n; k++) bytes.Add(utf8[k]);
            }
            else if (c is >= '\uDC80' and <= '\uDCFF') bytes.Add((byte)(c - 0xDC00));
            else
            {
                int n = (Rune.TryCreate(c, out var r) ? r : Rune.ReplacementChar).EncodeToUtf8(utf8);
                for (int k = 0; k < n; k++) bytes.Add(utf8[k]);
            }
        }
        return bytes.ToArray();
    }

    /// <summary>One printable line: control characters written out, unreadable bytes as a replacement mark.</summary>
    public static string Show(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\n') sb.Append("\\n");
            else if (c == '\r') sb.Append("\\r");
            else if (c == '\t') sb.Append("\\t");
            else if (char.IsControl(c)) sb.Append("\\x").Append(((int)c).ToString("x2"));
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) sb.Append(c).Append(text[++i]);
            else sb.Append(char.IsSurrogate(c) ? '\uFFFD' : c);
        }
        return sb.ToString();
    }
}

/// <summary>What statx says about one entry. The layout is the same on every kernel, unlike struct stat.</summary>
internal readonly record struct FsStat(uint Mode, uint Uid, ulong Dev, ulong Ino, uint Nlink, long Size, long Blocks, long Mtime, long Ctime, long Atime, ulong MountId, long Born = 0)
{
    public uint Type => Mode & 0xF000;
    public bool IsDir => Type == 0x4000;
    public bool IsFile => Type == 0x8000;
    public bool IsLink => Type == 0xA000;
    /// <summary>A socket, pipe or device: something a running program talks through, not data.</summary>
    public bool IsSpecial => Type is 0x1000 or 0xC000 or 0x2000 or 0x6000;
    public long DiskBytes => Blocks * 512;
    public DateTime Written => DateTime.UnixEpoch.AddSeconds(Mtime);
    /// <summary>The type and the moment it was made count too: ext4 gives the number of a file that was just deleted to the next one made.</summary>
    public bool SameAs(FsStat other) => Dev == other.Dev && Ino == other.Ino && Type == other.Type && Born == other.Born;
}

/// <summary>
/// The system calls the cleaner is built on (x86-64). Everything is relative to an open folder handle and nothing follows a link
/// unless it says so. A negative result is -errno.
/// </summary>
internal static unsafe class LinuxFs
{
    public const int EPERM = 1, ENOENT = 2, EACCES = 13, EBUSY = 16, EEXIST = 17, ENOTDIR = 20, EISDIR = 21,
        EINVAL = 22, ENOSPC = 28, EROFS = 30, ENAMETOOLONG = 36, ENOSYS = 38, ENOTEMPTY = 39, ELOOP = 40;

    public const int O_RDONLY = 0, O_WRONLY = 1, O_CREAT = 0x40, O_EXCL = 0x80, O_APPEND = 0x400, O_NONBLOCK = 0x800,
        O_DIRECTORY = 0x10000, O_NOFOLLOW = 0x20000, O_CLOEXEC = 0x80000, O_PATH = 0x200000;

    public const int AT_FDCWD = -100;
    const int AT_SYMLINK_NOFOLLOW = 0x100, AT_REMOVEDIR = 0x200, AT_NO_AUTOMOUNT = 0x800, AT_EMPTY_PATH = 0x1000;

    const long SYS_read = 0, SYS_write = 1, SYS_close = 3, SYS_fsync = 74, SYS_fchmod = 91, SYS_getdents64 = 217, SYS_openat = 257,
        SYS_mkdirat = 258, SYS_unlinkat = 263, SYS_renameat = 264, SYS_readlinkat = 267, SYS_renameat2 = 316, SYS_statx = 332;

    [DllImport("libc.so.6", SetLastError = true)] static extern long syscall(long number, long a, long b, long c, long d, long e);
    [DllImport("libc.so.6")] public static extern uint geteuid();
    [DllImport("libc.so.6")] public static extern uint getuid();
    [DllImport("libc.so.6", SetLastError = true)] static extern nint realpath(byte* path, byte* resolved);
    [DllImport("libc.so.6")] static extern int getpwuid_r(uint uid, Passwd* pwd, byte* buf, nint buflen, Passwd** result);

    [StructLayout(LayoutKind.Sequential)]
    struct Passwd { public nint Name, Password; public uint Uid, Gid; public nint Gecos, Dir, Shell; }

    static long Call(long number, long a = 0, long b = 0, long c = 0, long d = 0, long e = 0)
    {
        long r = syscall(number, a, b, c, d, e);
        return r >= 0 ? r : -Marshal.GetLastPInvokeError();
    }

    static byte[] Z(byte[] name)
    {
        var z = new byte[name.Length + 1];
        name.CopyTo(z, 0);
        return z;
    }

    static byte[] Z(string name) => Z(FsName.ToBytes(name));

    /// <returns>a handle, or -errno</returns>
    public static int OpenAt(int dir, byte[] name, int flags, uint mode = 0)
    {
        fixed (byte* p = Z(name)) return (int)Call(SYS_openat, dir, (long)p, flags | O_CLOEXEC, mode);
    }

    public static int Open(string path, int flags, uint mode = 0) => OpenAt(AT_FDCWD, FsName.ToBytes(path), flags, mode);

    public static void Close(int fd) { if (fd >= 0) Call(SYS_close, fd); }

    /// <summary>A handle on a folder reached without going through any link: every part of the path is opened in the one before it.</summary>
    /// <returns>a handle, or -errno (-ELOOP or -ENOTDIR: a link or a file sits on the way)</returns>
    public static int OpenDirNoLinks(string path, int finalFlags = O_PATH)
    {
        if (!path.StartsWith('/')) return -EINVAL;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        int fd = Open("/", (parts.Length == 0 ? finalFlags : O_PATH) | O_DIRECTORY);
        for (int i = 0; i < parts.Length && fd >= 0; i++)
        {
            if (parts[i] is "." or "..") { Close(fd); return -EINVAL; }
            int next = OpenAt(fd, FsName.ToBytes(parts[i]), (i == parts.Length - 1 ? finalFlags : O_PATH) | O_DIRECTORY | O_NOFOLLOW);
            Close(fd);
            fd = next;
        }
        return fd;
    }

    static int Statx(int dir, byte* name, int flags, out FsStat st)
    {
        byte* b = stackalloc byte[256];
        long r = Call(SYS_statx, dir, (long)name, flags | AT_NO_AUTOMOUNT, 0x1fff /* basic stats, time of birth, mount id */, (long)b);
        if (r < 0) { st = default; return (int)r; }
        static long Time(byte* at) => *(long*)at;
        ulong dev = ((ulong)*(uint*)(b + 136) << 32) | *(uint*)(b + 140);
        ulong mount = (*(uint*)b & 0x1000) != 0 ? *(ulong*)(b + 144) : 0;
        // nanoseconds; 0 where the file system does not know
        long born = (*(uint*)b & 0x800) != 0 ? Time(b + 80) * 1_000_000_000 + *(uint*)(b + 88) : 0;
        st = new FsStat(*(ushort*)(b + 28), *(uint*)(b + 20), dev, *(ulong*)(b + 32), *(uint*)(b + 16), *(long*)(b + 40),
            *(long*)(b + 48), Time(b + 112), Time(b + 96), Time(b + 64), mount, born);
        return 0;
    }

    /// <summary>About the entry itself: a link is reported as a link.</summary>
    public static int StatAt(int dir, byte[] name, out FsStat st)
    {
        fixed (byte* p = Z(name)) return Statx(dir, p, AT_SYMLINK_NOFOLLOW, out st);
    }

    public static int StatFd(int fd, out FsStat st)
    {
        byte zero = 0;
        return Statx(fd, &zero, AT_EMPTY_PATH, out st);
    }

    public static int LStat(string path, out FsStat st) => StatAt(AT_FDCWD, FsName.ToBytes(path), out st);

    /// <summary>Follows links, like stat.</summary>
    public static int Stat(string path, out FsStat st)
    {
        fixed (byte* p = Z(path)) return Statx(AT_FDCWD, p, 0, out st);
    }

    /// <summary>Names in an open folder, without "." and "..". Null with the error when it cannot be listed.</summary>
    public static List<byte[]>? ReadDir(int fd, out int error)
    {
        error = 0;
        var names = new List<byte[]>();
        const int Len = 64 * 1024;
        byte* buf = (byte*)NativeMemory.Alloc(Len);
        try
        {
            while (true)
            {
                long n = Call(SYS_getdents64, fd, (long)buf, Len);
                if (n < 0) { error = (int)-n; return null; }
                if (n == 0) return names;
                for (long at = 0; at < n; at += *(ushort*)(buf + at + 16))
                {
                    var name = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(buf + at + 19);
                    if (name.SequenceEqual("."u8) || name.SequenceEqual(".."u8)) continue;
                    names.Add(name.ToArray());
                }
            }
        }
        finally { NativeMemory.Free(buf); }
    }

    /// <summary>Names in the folder at this path (empty when it cannot be listed). A link as the last part is not followed.</summary>
    public static List<string> ListNames(string dir)
    {
        int fd = Open(dir, O_RDONLY | O_DIRECTORY | O_NOFOLLOW);
        if (fd < 0) return new();
        try { return ReadDir(fd, out _)?.Select(n => FsName.FromBytes(n)).ToList() ?? new(); }
        finally { Close(fd); }
    }

    public static int UnlinkAt(int dir, byte[] name, bool folder)
    {
        fixed (byte* p = Z(name)) return (int)Call(SYS_unlinkat, dir, (long)p, folder ? AT_REMOVEDIR : 0);
    }

    public static int RenameAt(int fromDir, byte[] from, int toDir, byte[] to, bool noReplace = false)
    {
        fixed (byte* a = Z(from))
        fixed (byte* b = Z(to))
        {
            if (!noReplace) return (int)Call(SYS_renameat, fromDir, (long)a, toDir, (long)b);
            int r = (int)Call(SYS_renameat2, fromDir, (long)a, toDir, (long)b, 1 /* RENAME_NOREPLACE */);
            if (r is not (-EINVAL or -ENOSYS)) return r;
            // a file system without the flag: check, then rename
            if (StatAt(toDir, to, out _) == 0) return -EEXIST;
            return (int)Call(SYS_renameat, fromDir, (long)a, toDir, (long)b);
        }
    }

    public static int MkdirAt(int dir, byte[] name, uint mode)
    {
        fixed (byte* p = Z(name)) return (int)Call(SYS_mkdirat, dir, (long)p, mode);
    }

    public static string? ReadLink(string path)
    {
        byte* buf = stackalloc byte[4096];
        fixed (byte* p = Z(path))
        {
            long n = Call(SYS_readlinkat, AT_FDCWD, (long)p, (long)buf, 4096);
            return n is < 0 or >= 4096 ? null : FsName.FromBytes(new ReadOnlySpan<byte>(buf, (int)n));
        }
    }

    /// <summary>Where an open handle is right now (null when /proc cannot say).</summary>
    public static string? PathOf(int fd) => ReadLink("/proc/self/fd/" + fd);

    public static int Write(int fd, ReadOnlySpan<byte> data)
    {
        fixed (byte* p = data)
        {
            int done = 0;
            while (done < data.Length)
            {
                long n = Call(SYS_write, fd, (long)(p + done), data.Length - done);
                if (n < 0) return (int)n;
                done += (int)n;
            }
            return 0;
        }
    }

    /// <summary>Reads until the end or until the buffer is full. Returns the count, or -errno.</summary>
    public static int Read(int fd, byte[] into)
    {
        fixed (byte* p = into)
        {
            int got = 0;
            while (got < into.Length)
            {
                long n = Call(SYS_read, fd, (long)(p + got), into.Length - got);
                if (n < 0) return (int)n;
                if (n == 0) break;
                got += (int)n;
            }
            return got;
        }
    }

    public static int Fsync(int fd) => (int)Call(SYS_fsync, fd);
    public static int Chmod(int fd, uint mode) => (int)Call(SYS_fchmod, fd, mode);

    /// <summary>The path with every link resolved, or null when it does not exist.</summary>
    public static string? RealPath(string path)
    {
        byte* buf = stackalloc byte[4096];
        fixed (byte* p = Z(path))
            return realpath(p, buf) == 0 ? null : FsName.FromBytes(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(buf));
    }

    /// <summary>The home folder in the account database.</summary>
    public static string? PasswdHome(uint uid)
    {
        byte* buf = stackalloc byte[16 * 1024];
        Passwd pwd; Passwd* found;
        if (getpwuid_r(uid, &pwd, buf, 16 * 1024, &found) != 0 || found == null || pwd.Dir == 0) return null;
        return FsName.FromBytes(MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)pwd.Dir));
    }

    public static string Explain(int error) => Math.Abs(error) switch
    {
        EACCES => "no permission",
        EPERM => "not allowed (marked immutable, or belongs to another user)",
        EBUSY => "in use (something is mounted there)",
        EROFS => "the file system is read-only",
        ENOTEMPTY => "folder not empty (things inside were kept)",
        ELOOP or ENOTDIR => "a link or a file sits where a folder was",
        ENOSPC => "no space left on the drive",
        ENAMETOOLONG => "the name is too long",
        ENOENT => "it is not there any more",
        var e => "system error " + e,
    };
}
