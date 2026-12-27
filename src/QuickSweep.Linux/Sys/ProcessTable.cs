using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using QuickSweep.Core;

namespace QuickSweep.Native;

/// <summary>
/// /proc, one pass: /proc/PID/stat for everyone and /proc/PID/status for the memory of everything that is not a kernel thread.
/// PrivateWs = RssAnon + RssShmem of the process (cheap, unlike smaps); Commit = the same plus its swap. CpuTime is in 100 ns units as on
/// Windows; CreateTime is the kernel's start time in clock ticks: it never changes for a process.
/// </summary>
internal static class ProcessTable
{
    public static volatile int WatchPid;

    const uint KernelThread = 0x00200000;                   // PF_KTHREAD in the flags of stat
    static readonly object L = new();
    static byte[] _buffer = new byte[8192];
    static long _hz;

    public static List<ProcInfo> Read() => Read(out _);

    /// <param name="threads">always empty: it feeds Game Mode, which is not on Linux</param>
    public static List<ProcInfo> Read(out (int ready, int running) threads)
    {
        threads = default;
        lock (L)
        {
            var list = new List<ProcInfo>(512);
            if (_hz == 0) _hz = ClockTicks();
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(Host.Real("/proc")))
                {
                    int slash = dir.LastIndexOfAny(Separators);
                    if (!int.TryParse(dir.AsSpan(slash + 1), out int pid) || pid <= 0) continue;
                    if (ReadOne(dir, pid) is { } p) list.Add(p);
                }
            }
            catch { }
            return list;
        }
    }

    static readonly char[] Separators = { '/', '\\' };

    static ProcInfo? ReadOne(string dir, int pid)
    {
        int n = Slurp(dir + "/stat");
        if (n <= 0 || !TryParseStat(_buffer.AsSpan(0, n), out var s)) return null;       // gone between listing and reading

        long anon = 0, shmem = 0, rss = 0, swap = 0;
        uint uid = 0;
        if ((s.Flags & KernelThread) == 0)
        {
            n = Slurp(dir + "/status");
            if (n <= 0) return null;
            bool split = false;
            var text = _buffer.AsSpan(0, n);
            while (text.Length > 0)
            {
                int eol = text.IndexOf((byte)'\n');
                var line = eol < 0 ? text : text[..eol];
                text = eol < 0 ? default : text[(eol + 1)..];
                if (line.StartsWith("Uid:"u8)) uid = (uint)Number(line[4..]);
                else if (line.StartsWith("VmRSS:"u8)) rss = Number(line[6..]) * 1024;
                else if (line.StartsWith("RssAnon:"u8)) { anon = Number(line[8..]) * 1024; split = true; }
                else if (line.StartsWith("RssShmem:"u8)) shmem = Number(line[9..]) * 1024;
                else if (line.StartsWith("VmSwap:"u8)) { swap = Number(line[7..]) * 1024; break; }   // the last one needed
            }
            if (!split) anon = rss;                                                               // kernels before 4.5
        }
        ProcDetails.SetOwner(pid, s.Start, uid, (s.Flags & KernelThread) != 0, s.Name);
        long ws = anon + shmem;
        return new ProcInfo(pid, s.Parent, s.Name, ws, rss, ws + swap, s.Ticks * (10_000_000 / _hz), s.Start, s.Threads, s.Session);
    }

    public readonly record struct Stat(string Name, char State, int Parent, int Session, uint Flags, long Ticks, int Threads, long Start);

    /// <summary>"pid (name) state ppid pgrp session tty tpgid flags ...": the name may hold spaces and brackets, so it ends at the last ")".</summary>
    public static bool TryParseStat(ReadOnlySpan<byte> text, out Stat stat)
    {
        stat = default;
        int open = text.IndexOf((byte)'('), close = text.LastIndexOf((byte)')');
        if (open < 0 || close <= open || close + 2 >= text.Length) return false;
        var name = System.Text.Encoding.UTF8.GetString(text[(open + 1)..close]);
        var rest = text[(close + 2)..];
        char state = (char)rest[0];
        int parent = 0, session = 0, threads = 0; uint flags = 0; long utime = 0, stime = 0, start = -1;
        for (int field = 0; rest.Length > 0 && field <= 19; field++)      // field 0 is the state
        {
            int space = rest.IndexOf((byte)' ');
            var token = space < 0 ? rest : rest[..space];
            rest = space < 0 ? default : rest[(space + 1)..];
            switch (field)
            {
                case 1: parent = (int)Number(token); break;
                case 3: session = (int)Number(token); break;
                case 6: flags = (uint)Number(token); break;
                case 11: utime = Number(token); break;
                case 12: stime = Number(token); break;
                case 17: threads = (int)Number(token); break;
                case 19: start = Number(token); break;
            }
        }
        if (start < 0) return false;
        stat = new Stat(name, state, parent, session, flags, utime + stime, threads, start);
        return true;
    }

    /// <summary>The start time of a process now, or -1: to be sure a pid still is the same program before acting on it.</summary>
    public static long StartTime(int pid)
    {
        lock (L)
        {
            int n = Slurp(Host.Real($"/proc/{pid}/stat"));
            return n > 0 && TryParseStat(_buffer.AsSpan(0, n), out var s) ? s.Start : -1;
        }
    }

    /// <summary>The first run of digits.</summary>
    static long Number(ReadOnlySpan<byte> s)
    {
        long v = 0; bool any = false;
        foreach (var b in s)
        {
            if (b is >= (byte)'0' and <= (byte)'9') { v = v * 10 + (b - '0'); any = true; }
            else if (any) break;
        }
        return v;
    }

    /// <summary>Reads a whole small file into the shared buffer without allocating per file; -1 when it cannot be read.</summary>
    static int Slurp(string path)
    {
        try
        {
            using SafeFileHandle h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            int n = 0;
            while (true)
            {
                if (n == _buffer.Length)
                {
                    if (n >= 1 << 20) break;
                    Array.Resize(ref _buffer, n * 2);
                }
                int got = RandomAccess.Read(h, _buffer.AsSpan(n), n);
                if (got <= 0) break;
                n += got;
            }
            return n;
        }
        catch { return -1; }
    }

    static long ClockTicks()
    {
        if (Host.IsFixture || !OperatingSystem.IsLinux()) return 100;
        long hz = sysconf(2);            // _SC_CLK_TCK
        return hz > 0 ? hz : 100;
    }
    [DllImport("libc")] static extern nint sysconf(int name);
}
