using QuickSweep.Native;

namespace QuickSweep.Core.Cleaner;

internal interface ITreeVisitor
{
    /// <summary>A folder, before it is opened. False: leave it and everything in it alone.</summary>
    bool Enter(int parent, byte[] name, FsStat st, string path);
    /// <summary>A folder that was just opened and listed. False: leave its content alone.</summary>
    bool Listed(int folder, List<byte[]> names, string path);
    /// <summary>Anything that is not a folder, a link included.</summary>
    void Entry(int parent, byte[] name, FsStat st, string path);
    /// <summary>A folder that was entered, after its content.</summary>
    void Leave(int parent, byte[] name, FsStat st, string path);
    /// <summary>Something that was skipped, and why.</summary>
    void Problem(string path, string why, bool mounted = false);
}

/// <summary>The folder that was being walked is no longer where it was.</summary>
internal sealed class FolderMovedException : IOException
{
    public FolderMovedException(string path) : base($"a folder was moved while it was being worked on ({path}): stopped") { }
}

/// <summary>
/// Depth first through an open folder, every step relative to the handle before it. Links are never followed, another file system
/// or a mount is never entered, and only a few handles stay open however deep the tree goes.
/// </summary>
internal static class TreeWalk
{
    const int MaxOpen = 64, MaxDepth = 4000;

    sealed class Frame
    {
        public byte[] Name = Array.Empty<byte>();
        public string Path = "";
        public FsStat Stat;
        public int Fd = -1, Next;
        public List<byte[]> Names = null!;
    }

    /// <param name="root">a handle of the caller, open for reading; it stays open</param>
    public static void Run(int root, FsStat rootStat, string rootPath, IReadOnlySet<string> mounts, ITreeVisitor v, CancellationToken ct)
    {
        var names = LinuxFs.ReadDir(root, out int error);
        if (names == null) { v.Problem(rootPath, LinuxFs.Explain(error)); return; }
        if (!v.Listed(root, names, rootPath)) return;
        var stack = new List<Frame> { new() { Path = rootPath, Stat = rootStat, Fd = root, Names = names } };
        try
        {
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var f = stack[^1];
                if (f.Next < f.Names.Count) Step(stack, f, rootStat, mounts, v);
                else Pop(stack, v);
            }
        }
        finally
        {
            for (int i = 1; i < stack.Count; i++) LinuxFs.Close(stack[i].Fd);
        }
    }

    static void Step(List<Frame> stack, Frame f, FsStat rootStat, IReadOnlySet<string> mounts, ITreeVisitor v)
    {
        var name = f.Names[f.Next++];
        var path = LinuxEnv.Join(f.Path, FsName.FromBytes(name));
        int r = LinuxFs.StatAt(f.Fd, name, out var st);
        if (r == -LinuxFs.ENOENT) return;
        if (r != 0) { v.Problem(path, LinuxFs.Explain(r)); return; }
        // a mount point shows the file system mounted there (a bind mount of the same one has another mount id, or is in the list)
        if (mounts.Contains(path) || (st.MountId != 0 && rootStat.MountId != 0 && st.MountId != rootStat.MountId))
        { v.Problem(path, "another drive or folder is mounted here", mounted: true); return; }
        if (!st.IsDir) { v.Entry(f.Fd, name, st, path); return; }
        if (st.Dev != rootStat.Dev) { v.Problem(path, "is on another file system"); return; }
        if (stack.Count >= MaxDepth) { v.Problem(path, "nested too deeply"); return; }
        if (!v.Enter(f.Fd, name, st, path)) return;

        int fd = LinuxFs.OpenAt(f.Fd, name, LinuxFs.O_RDONLY | LinuxFs.O_DIRECTORY | LinuxFs.O_NOFOLLOW);
        if (fd < 0) { v.Problem(path, fd is -LinuxFs.ELOOP or -LinuxFs.ENOTDIR ? "changed while it was being looked at" : LinuxFs.Explain(fd)); return; }
        bool keep = false;
        try
        {
            if (LinuxFs.StatFd(fd, out var opened) != 0 || !opened.SameAs(st)) { v.Problem(path, "changed while it was being looked at"); return; }
            var names = LinuxFs.ReadDir(fd, out int error);
            if (names == null) { v.Problem(path, LinuxFs.Explain(error)); return; }
            if (!v.Listed(fd, names, path)) return;
            stack.Add(new Frame { Name = name, Path = path, Stat = st, Fd = fd, Names = names });
            keep = true;
            int old = stack.Count - 1 - MaxOpen;
            if (old > 0) { LinuxFs.Close(stack[old].Fd); stack[old].Fd = -1; }
        }
        finally { if (!keep) LinuxFs.Close(fd); }
    }

    static void Pop(List<Frame> stack, ITreeVisitor v)
    {
        var f = stack[^1];
        if (stack.Count == 1) { stack.Clear(); return; }
        var parent = stack[^2];
        if (parent.Fd < 0)
        {
            // the handle was closed to keep few open: get it back from the child, and make sure it is the same folder
            int up = LinuxFs.OpenAt(f.Fd, ".."u8.ToArray(), LinuxFs.O_RDONLY | LinuxFs.O_DIRECTORY | LinuxFs.O_NOFOLLOW);
            if (up < 0 || LinuxFs.StatFd(up, out var st) != 0 || !st.SameAs(parent.Stat))
            {
                LinuxFs.Close(up);
                throw new FolderMovedException(parent.Path);
            }
            parent.Fd = up;
        }
        LinuxFs.Close(f.Fd);
        stack.RemoveAt(stack.Count - 1);
        v.Leave(parent.Fd, f.Name, f.Stat, f.Path);
    }
}

/// <summary>What is in a file or folder, without changing anything.</summary>
internal sealed record Inspection(long Bytes, long Files, DateTime Newest, DateTime Touched, int Links, int Foreign, int Special, int Unreadable, string? Deny);

internal sealed class TreeInspector : ITreeVisitor
{
    readonly PathGuard? _guard;
    readonly IReadOnlyList<string>? _openings;
    readonly uint _uid;
    readonly Dictionary<(ulong, ulong), int> _linked = new();
    long _bytes, _files, _newest, _touched;
    int _links, _foreign, _special, _unreadable;
    string? _deny;

    TreeInspector(PathGuard? guard, IReadOnlyList<string>? openings, uint uid) { _guard = guard; _openings = openings; _uid = uid; }

    /// <summary>Measures a file, folder or link. With a guard, also says why the folder must not be touched.</summary>
    public static Inspection Inspect(string path, PathGuard? guard, IReadOnlyList<string>? openings, IReadOnlySet<string> mounts, uint uid, CancellationToken ct)
    {
        var v = new TreeInspector(guard, openings, uid);
        int r = LinuxFs.LStat(path, out var st);
        if (r != 0) return v.Result(LinuxFs.Explain(r));
        v.Age(st);
        if (!st.IsDir)
        {
            if (!st.IsLink) v.Count(st);
            return v.Result();
        }
        int fd = LinuxFs.Open(path, LinuxFs.O_RDONLY | LinuxFs.O_DIRECTORY | LinuxFs.O_NOFOLLOW);
        if (fd < 0) { v._unreadable++; return v.Result(); }
        try { TreeWalk.Run(fd, st, path, mounts, v, ct); }
        catch (FolderMovedException e) { v._deny ??= e.Message; }
        finally { LinuxFs.Close(fd); }
        return v.Result();
    }

    Inspection Result(string? deny = null) => new(_bytes, _files, DateTime.UnixEpoch.AddSeconds(_newest), DateTime.UnixEpoch.AddSeconds(_touched),
        _links, _foreign, _special, _unreadable, _deny ?? deny);

    void Age(FsStat st)
    {
        if (st.Mtime > _newest) _newest = st.Mtime;
        // a folder's access time changes when it is merely listed, so only files count for "was this used lately"
        long used = Math.Max(Math.Max(st.Mtime, st.Ctime), st.IsDir ? 0 : st.Atime);
        if (used > _touched) _touched = used;
    }

    // the system parts are only measured, whoever owns them
    bool Theirs(FsStat st) => _uid != CleanerEngine.AnyOwner && st.Uid != _uid;

    void Count(FsStat st)
    {
        if (Theirs(st)) { _foreign++; return; }
        if (st.IsSpecial) { _special++; return; }
        _files++;
        // a file with several names frees its space only when all of them are inside
        if (st.Nlink > 1)
        {
            var id = (st.Dev, st.Ino);
            _linked[id] = _linked.GetValueOrDefault(id) + 1;
            // the system parts are shown with what they hold (Flatpak runtimes are all hard links into one store)
            if (_linked[id] != (_uid == CleanerEngine.AnyOwner ? 1 : st.Nlink)) return;
        }
        _bytes += st.DiskBytes;
    }

    public bool Enter(int parent, byte[] name, FsStat st, string path)
    {
        if (Theirs(st)) { _foreign++; return false; }
        Age(st);
        if (_guard?.CheckInside(path, st, _openings) is { Allowed: false } no) _deny ??= $"contains a protected folder: {FsName.Show(path)} ({no.Reason})";
        return true;
    }

    public bool Listed(int folder, List<byte[]> names, string path)
    {
        if (_guard != null && IsRepository(folder, names)) _deny ??= "contains a git repository: " + FsName.Show(path);
        return true;
    }

    public void Entry(int parent, byte[] name, FsStat st, string path)
    {
        Age(st);
        if (_guard?.CheckFile(path) is { Allowed: false } no) _deny ??= $"contains a protected file: {FsName.Show(path)} ({no.Reason})";
        if (st.IsLink) _links++; else Count(st);
    }

    public void Leave(int parent, byte[] name, FsStat st, string path) { }

    public void Problem(string path, string why, bool mounted = false)
    {
        if (mounted) _deny ??= "contains a mounted file system: " + FsName.Show(path);
        else _unreadable++;
    }

    /// <summary>A folder with a .git in it, or a bare repository (HEAD, objects and refs).</summary>
    public static bool IsRepository(int folder, List<byte[]> names)
    {
        bool Has(ReadOnlySpan<byte> name)
        {
            foreach (var n in names) if (n.AsSpan().SequenceEqual(name)) return true;
            return false;
        }
        bool IsFolder(string name) => LinuxFs.StatAt(folder, FsName.ToBytes(name), out var st) == 0 && st.IsDir;
        return Has(".git"u8) || (Has("HEAD"u8) && Has("objects"u8) && Has("refs"u8) && IsFolder("objects") && IsFolder("refs"));
    }

    public static bool IsRepository(string dir)
    {
        bool Is(string name, bool folder) => LinuxFs.LStat(LinuxEnv.Join(dir, name), out var st) == 0 && (!folder || st.IsDir);
        return Is(".git", false) || (Is("HEAD", false) && Is("objects", true) && Is("refs", true));
    }
}
