using QuickSweep.Native;

namespace QuickSweep.Core.Cleaner;

public sealed record DeleteResult(string Path, DeleteMode Mode, long Bytes, bool Success, string Message);

/// <summary>
/// Deletes what a scan offered and the guard still allows. Right before an item is touched, its category is asked again whether
/// it offers it, and every check of the scan runs again. The delete itself works through folder handles: the parent is opened
/// without following a link anywhere on the way, every entry is looked up relative to its folder's handle, links are removed as
/// links, another file system is never entered, what belongs to someone else stays, and a folder that is moved while it is being
/// emptied stops the work. A category folder is emptied, never removed. Every action goes to deletions.log.
/// </summary>
public sealed class Deleter
{
    readonly CleanContext _ctx;
    static readonly object LogLock = new();
    static long _logBytes = -1;

    public Deleter(CleanContext ctx) { _ctx = ctx; DryRun = ctx.Settings.CleanerDryRun; }

    /// <summary>Everything except the last step. Taken from the settings.</summary>
    public bool DryRun { get; init; }
    /// <summary>Test hook: called after a folder has been listed and before any of its entries is looked at.</summary>
    internal Action<string, IReadOnlyList<string>>? AfterEnumerate { get; init; }
    /// <summary>Test hook: called after the checks of an item and of each sub-folder, before it is opened.</summary>
    internal Action<string>? BeforeOpen { get; init; }

    public List<DeleteResult> Run(IReadOnlyList<CleanItem> items, bool forceRecycle, IProgress<(int done, int total, string path)>? progress, CancellationToken ct)
    {
        var results = new List<DeleteResult>();
        var catalogue = Categories.Linux().ToDictionary(c => c.Info.Id);
        var spots = new Dictionary<string, List<Spot>>();
        _ctx.Refresh();
        int done = 0;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report((done++, items.Count, item.Path));
            var mode = forceRecycle ? DeleteMode.Recycle : item.Mode;
            try
            {
                LinuxCategory? cat = catalogue.GetValueOrDefault(item.Category);
                if (cat != null && !spots.ContainsKey(item.Category)) spots[item.Category] = cat.Spots(_ctx).ToList();
                results.Add(One(item, mode, cat, cat == null ? null : spots[item.Category], ct));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                Note(mode, "FAILED", 0, item.Path, e.Message);
                results.Add(new DeleteResult(item.Path, mode, 0, false, e.Message));
            }
        }
        progress?.Report((items.Count, items.Count, ""));
        return results;
    }

    DeleteResult Refuse(CleanItem item, DeleteMode mode, string why)
    {
        Note(mode, "REFUSED", item.Bytes, item.Path, why);
        return new DeleteResult(item.Path, mode, 0, false, "refused: " + why);
    }

    DeleteResult Gone(CleanItem item, DeleteMode mode)
    {
        Note(mode, "GONE", 0, item.Path, "already removed");
        return new DeleteResult(item.Path, mode, 0, true, "already gone");
    }

    DeleteResult One(CleanItem item, DeleteMode mode, LinuxCategory? cat, List<Spot>? spots, CancellationToken ct)
    {
        if (_ctx.Env.Unusable is { } unusable) return Refuse(item, mode, unusable);
        if (cat == null || spots == null) return Refuse(item, mode, "not something Quick Sweep offers");
        if (cat.Info.ManagedByWindows) return Refuse(item, mode, "needs your password: Quick Sweep never does this itself");
        if (cat.Info.Id == "trash" && mode == DeleteMode.Recycle) return Refuse(item, mode, "it is already in the trash");
        var path = item.Path;
        if (PathGuard.Normalize(path) != path) return Refuse(item, mode, "not a full, plain path");
        if (LinuxFs.LStat(path, out var st) == -LinuxFs.ENOENT) return Gone(item, mode);

        var spot = spots.FirstOrDefault(s => s.Children ? LinuxEnv.ParentOf(path) == s.Path : s.Path == path);
        if (spot == null) return Refuse(item, mode, "this category does not offer it (any more)");

        // what the catalogue sends to the trash is never deleted for good, whatever the item says
        if ((spot.Mode ?? cat.Info.Mode) == DeleteMode.Recycle) mode = DeleteMode.Recycle;

        var verdict = CleanerEngine.Judge(_ctx, cat, spot, path, st, _ctx.Env.MountPoints(), ct);
        if (verdict.NotYet != null) return Refuse(item, mode, "no longer qualifies: " + verdict.NotYet);
        if (verdict.Denied != null) return Refuse(item, mode, verdict.Denied);
        // the person confirmed what the scan showed, not whatever has that name now (another file of the same name in the trash)
        if (item.Seen != default && item.Seen != (st.Dev, st.Ino, st.Born)) return Refuse(item, mode, "it is not the one that was scanned: scan again");
        long bytes = verdict.Look.Bytes;
        bool keepFolder = st.IsDir && !spot.Children && !cat.RemovesFolder;

        if (DryRun)
        {
            string what = st.IsLink ? "only the link would be removed, what it points to stays"
                : $"would {(mode == DeleteMode.Recycle ? "move to the trash" : "delete permanently")}" + (keepFolder ? " the content (the folder stays)" : "");
            Note(null, "DRYRUN", bytes, path, what);
            return new DeleteResult(path, mode, bytes, true, "dry run: " + what);
        }

        BeforeOpen?.Invoke(path);
        // from here on only handles: the parent is reached without going through a link
        var parentPath = LinuxEnv.ParentOf(path);
        int parent = LinuxFs.OpenDirNoLinks(parentPath, LinuxFs.O_RDONLY);
        if (parent < 0) return Refuse(item, mode, "the folder it is in cannot be opened safely: " + LinuxFs.Explain(parent));
        try
        {
            var name = FsName.ToBytes(LinuxEnv.NameOf(path));
            if (LinuxFs.PathOf(parent) != parentPath) return Refuse(item, mode, "the folder it is in was moved");
            if (LinuxFs.StatFd(parent, out var above) != 0) return Refuse(item, mode, "the folder it is in cannot be inspected");
            int r = LinuxFs.StatAt(parent, name, out var now);
            if (r == -LinuxFs.ENOENT) return Gone(item, mode);
            if (r != 0) return Refuse(item, mode, LinuxFs.Explain(r));
            // the very thing that was just judged, not one that was put in its place
            if (!now.SameAs(st)) return Refuse(item, mode, "it changed while it was being looked at");
            if (now.Uid != _ctx.Env.Uid) return Refuse(item, mode, "belongs to another user");
            if (now.MountId != above.MountId) return Refuse(item, mode, "is a mounted file system");
            if (now.IsSpecial) return Refuse(item, mode, "a socket or pipe: a program may be using it");

            if (now.IsLink)
            {
                if (!spot.Children) return Refuse(item, mode, "is a link to another place: Quick Sweep never follows links");
                r = LinuxFs.UnlinkAt(parent, name, false);
                if (r != 0) return Failed(item, mode, 0, LinuxFs.Explain(r));
                Note(null, "LINK", 0, path, "link removed, target untouched");
                Forget(cat, path);
                return new DeleteResult(path, mode, 0, true, "link removed (target kept)");
            }

            if (!now.IsDir)
            {
                if (mode == DeleteMode.Recycle)
                {
                    var why = Trash.Move(parent, name, path, now, _ctx.Env);
                    return why == null ? Done(item, mode, bytes, "moved to the trash") : Failed(item, mode, 0, why);
                }
                r = LinuxFs.UnlinkAt(parent, name, false);
                if (r != 0) return Failed(item, mode, 0, LinuxFs.Explain(r));
                Forget(cat, path);
                return Done(item, mode, bytes, "deleted");
            }

            int folder = LinuxFs.OpenAt(parent, name, LinuxFs.O_RDONLY | LinuxFs.O_DIRECTORY | LinuxFs.O_NOFOLLOW);
            if (folder < 0) return Failed(item, mode, 0, LinuxFs.Explain(folder));
            try
            {
                if (LinuxFs.StatFd(folder, out var held) != 0 || !held.SameAs(now) || held.Uid != _ctx.Env.Uid)
                    return Refuse(item, mode, "it changed while it was being looked at");

                if (mode == DeleteMode.Recycle)
                {
                    if (!keepFolder)
                    {
                        var why = Trash.Move(parent, name, path, now, _ctx.Env);
                        return why == null ? Done(item, mode, bytes, "moved to the trash") : Failed(item, mode, 0, why);
                    }
                    return TrashContent(item, mode, folder, held, path, bytes);
                }

                var eraser = new Eraser(this, folder, path, new[] { cat.Opening(spot, path) });
                try
                {
                    TreeWalk.Run(folder, held, path, _ctx.Env.MountPoints(), eraser, ct);
                    if (!keepFolder)
                    {
                        eraser.StillThere(parent, parentPath);
                        r = LinuxFs.UnlinkAt(parent, name, true);
                        if (r != 0 && (r != -LinuxFs.ENOTEMPTY || eraser.Kept == 0)) eraser.Keep(path, LinuxFs.Explain(r));
                    }
                }
                catch (FolderMovedException e)
                {
                    Note(mode, "STOPPED", eraser.Freed, path, e.Message);
                    return new DeleteResult(path, mode, eraser.Freed, false, e.Message);
                }
                if (eraser.Kept > 0)
                {
                    string msg = $"partly deleted: {eraser.Kept} thing(s) were kept ({eraser.First})";
                    Note(mode, "PARTIAL", eraser.Freed, path, msg);
                    return new DeleteResult(path, mode, eraser.Freed, false, msg);
                }
                if (!keepFolder) Forget(cat, path);
                return Done(item, mode, eraser.Freed, keepFolder ? "emptied" : "deleted");
            }
            finally { LinuxFs.Close(folder); }
        }
        finally { LinuxFs.Close(parent); }
    }

    /// <summary>A cache folder sent to the trash: what is in it moves, the folder stays.</summary>
    DeleteResult TrashContent(CleanItem item, DeleteMode mode, int folder, FsStat held, string path, long bytes)
    {
        var names = LinuxFs.ReadDir(folder, out int error);
        if (names == null) return Failed(item, mode, 0, LinuxFs.Explain(error));
        int kept = 0; string? first = null;
        foreach (var name in names)
        {
            var child = LinuxEnv.Join(path, FsName.FromBytes(name));
            var why = LinuxFs.StatAt(folder, name, out var st) != 0 ? null
                : st.Uid != _ctx.Env.Uid ? "belongs to another user"
                : st.MountId != held.MountId ? "is a mounted file system"
                : LinuxFs.PathOf(folder) != path ? "the folder was moved"
                : Trash.Move(folder, name, child, st, _ctx.Env);
            if (why != null) { kept++; first ??= $"{why}: {FsName.Show(child)}"; }
        }
        if (kept > 0) return Failed(item, mode, 0, $"{kept} thing(s) were kept ({first})");
        return Done(item, mode, bytes, "moved to the trash");
    }

    void Forget(LinuxCategory cat, string path) { if (cat.Info.Id == "trash") Trash.Forget(path, _ctx.Env); }

    DeleteResult Done(CleanItem item, DeleteMode mode, long bytes, string message)
    {
        Note(mode, "OK", bytes, item.Path, message);
        return new DeleteResult(item.Path, mode, bytes, true, message);
    }

    DeleteResult Failed(CleanItem item, DeleteMode mode, long bytes, string why)
    {
        Note(mode, "FAILED", bytes, item.Path, why);
        return new DeleteResult(item.Path, mode, bytes, false, why);
    }

    /// <summary>Appends to deletions.log in the state folder. One line per action, whatever the file is called.</summary>
    void Note(DeleteMode? mode, string result, long bytes, string path, string note)
    {
        try
        {
            lock (LogLock)
            {
                if (_logBytes < 0) _logBytes = SafeIo.LengthOrZero(Paths.File("deletions.log"));
                if (_logBytes > 2_000_000) { StateIo.Rotate("deletions.log"); _logBytes = 0; }
                var tag = DryRun ? "DRYRUN" : mode?.ToString().ToUpperInvariant() ?? "PERMANENT";
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | {tag,-9} | {result,-7} | {bytes,14} | {FsName.Show(path)} | {FsName.Show(note)}\n";
                if (StateIo.AppendText("deletions.log", line)) _logBytes += line.Length;
            }
        }
        catch { }
    }

    /// <summary>Empties a folder through its handle.</summary>
    sealed class Eraser : ITreeVisitor
    {
        readonly Deleter _d;
        readonly int _root;
        readonly string _rootPath;
        readonly string[] _openings;
        public long Freed;
        public int Kept;
        public string? First;

        public Eraser(Deleter d, int root, string rootPath, string[] openings) { _d = d; _root = root; _rootPath = rootPath; _openings = openings; }

        public void Keep(string path, string why) { Kept++; First ??= $"{why}: {FsName.Show(path)}"; }

        /// <summary>Nothing is deleted from a folder that is not where it was when the work began.</summary>
        public void StillThere(int folder, string path)
        {
            // /proc cannot name a path longer than a page: for those the top of the tree is checked
            bool deep = path.Length > 1300;
            if (LinuxFs.PathOf(deep ? _root : folder) != (deep ? _rootPath : path)) throw new FolderMovedException(FsName.Show(path));
        }

        public bool Listed(int folder, List<byte[]> names, string path)
        {
            _d.AfterEnumerate?.Invoke(path, names.Select(n => FsName.FromBytes(n)).ToList());
            StillThere(folder, path);
            if (!TreeInspector.IsRepository(folder, names)) return true;
            Keep(path, "holds a git repository");
            return false;
        }

        public bool Enter(int parent, byte[] name, FsStat st, string path)
        {
            if (st.Uid != _d._ctx.Env.Uid) { Keep(path, "belongs to another user"); return false; }
            var guard = _d._ctx.Guard.CheckInside(path, st, _openings);
            if (!guard.Allowed) { Keep(path, guard.Reason); return false; }
            _d.BeforeOpen?.Invoke(path);
            return true;
        }

        public void Entry(int parent, byte[] name, FsStat st, string path)
        {
            if (st.Uid != _d._ctx.Env.Uid) { Keep(path, "belongs to another user"); return; }
            if (st.IsSpecial) { Keep(path, "a socket or pipe (a program may be using it)"); return; }
            var guard = _d._ctx.Guard.CheckFile(path);
            if (!guard.Allowed) { Keep(path, guard.Reason); return; }
            StillThere(parent, LinuxEnv.ParentOf(path));
            // unlinkat never follows a link, and without AT_REMOVEDIR never removes a folder that was put here meanwhile
            int r = LinuxFs.UnlinkAt(parent, name, false);
            if (r == -LinuxFs.ENOENT) return;
            if (r != 0) Keep(path, LinuxFs.Explain(r));
            else if (!st.IsLink && st.Nlink == 1) Freed += st.DiskBytes;
        }

        public void Leave(int parent, byte[] name, FsStat st, string path)
        {
            StillThere(parent, LinuxEnv.ParentOf(path));
            int r = LinuxFs.UnlinkAt(parent, name, true);
            // not empty because something inside was kept: that has been counted already
            if (r != 0 && r != -LinuxFs.ENOENT && (r != -LinuxFs.ENOTEMPTY || Kept == 0)) Keep(path, LinuxFs.Explain(r));
        }

        public void Problem(string path, string why, bool mounted = false) => Keep(path, why);
    }
}
