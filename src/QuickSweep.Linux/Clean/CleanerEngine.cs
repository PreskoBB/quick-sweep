using QuickSweep.Native;

namespace QuickSweep.Core.Cleaner;

public sealed class CleanContext
{
    public AppSettings Settings { get; }
    public PathGuard Guard { get; }
    internal LinuxEnv Env { get; }

    public CleanContext(AppSettings s) : this(s, LinuxEnv.Current()) { }

    internal CleanContext(AppSettings s, LinuxEnv env)
    {
        Settings = s; Env = env;
        Guard = new PathGuard(env, s.ProtectedFolders);
    }

    // what runs and what is open change while a person reads the list: looked at again at the start of every run, and every second
    IReadOnlyList<RunningProgram>? _programs;
    IReadOnlySet<string>? _open;
    long _programsAt, _openAt;

    internal void Refresh() { _programs = null; _open = null; }

    internal IReadOnlyList<RunningProgram> Programs()
    {
        if (_programs == null || Environment.TickCount64 - _programsAt > 1000) { _programs = Env.Programs(); _programsAt = Environment.TickCount64; }
        return _programs;
    }

    internal bool InUse(string path) => OpenPaths().Any(p => LinuxEnv.IsUnder(p, path));

    /// <summary>Something inside is open or running. The folder's own name does not count: it may only be the value of a variable.</summary>
    internal bool InUseInside(string path) => OpenPaths().Any(p => p != path && LinuxEnv.IsUnder(p, path));

    IReadOnlySet<string> OpenPaths()
    {
        if (_open == null || Environment.TickCount64 - _openAt > 1000) { _open = Env.OpenPaths(); _openAt = Environment.TickCount64; }
        return _open;
    }
}

/// <summary>Measures every category (a dry run: nothing is changed).</summary>
public static class CleanerEngine
{
    internal const uint AnyOwner = uint.MaxValue;

    /// <summary>Measures every category. Reads only.</summary>
    public static List<CategoryResult> ScanAll(CleanContext ctx, IProgress<string>? progress, CancellationToken ct)
    {
        if (Demo.On) return CleanDemo.Results();
        var results = new List<CategoryResult>();
        if (ctx.Env.Unusable is { } unusable)
        {
            results.Add(new CategoryResult { Category = new CleanCategory { Id = "unavailable", Title = "Disk cleaner" }, Error = unusable });
            return results;
        }
        ctx.Refresh();
        foreach (var cat in Categories.Linux())
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(cat.Info.Title);
            var res = new CategoryResult { Category = cat.Info };
            try
            {
                var mounts = ctx.Env.MountPoints();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var spot in cat.Spots(ctx).ToList())
                {
                    ct.ThrowIfCancellationRequested();
                    if (LinuxFs.LStat(spot.Path, out var top) != 0) continue;
                    var targets = spot.Children && top.IsDir
                        ? LinuxFs.ListNames(spot.Path).Select(n => LinuxEnv.Join(spot.Path, n))
                        : new[] { spot.Path };
                    foreach (var path in targets)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (spot.Children && path == spot.Path && !top.IsLink) continue;
                        if (seen.Add(path) && Item(ctx, cat, spot, path, mounts, ct) is { } item) res.Items.Add(item);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { res.Error = e.Message; Log.Write($"clean scan {cat.Info.Id}: {e.Message}"); }
            res.Items.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
            results.Add(res);
        }
        return results;
    }

    static CleanItem? Item(CleanContext ctx, LinuxCategory cat, Spot spot, string path, IReadOnlySet<string> mounts, CancellationToken ct)
    {
        if (LinuxFs.LStat(path, out var st) != 0) return null;
        var v = Judge(ctx, cat, spot, path, st, mounts, ct);
        if (v.NotYet != null) return null;
        var look = v.Look;
        bool managed = cat.Info.ManagedByWindows;
        if (managed && look.Bytes == 0 && look.Unreadable == 0) return null;
        if (!managed && st.IsDir && look.Bytes == 0 && look.Files == 0) return null;   // empty folders are noise

        var notes = new List<string>();
        if (!managed && look.Foreign > 0) notes.Add($"{look.Foreign} thing(s) of another user are kept");
        if (!managed && look.Special > 0) notes.Add("sockets and pipes are kept");
        if (look.Unreadable > 0) notes.Add(managed ? "not all of it can be read without your password" : "some of it cannot be read and is kept");
        return new CleanItem
        {
            Category = cat.Info.Id, Path = path, IsDirectory = st.IsDir,
            Display = spot.Children && path != spot.Path ? $"{spot.Display}/{FsName.Show(LinuxEnv.NameOf(path))}" : FsName.Show(spot.Display),
            Bytes = look.Bytes, Files = look.Files, Newest = look.Newest, LinksInside = look.Links, IsLink = st.IsLink,
            Seen = (st.Dev, st.Ino, st.Born), Mode = spot.Mode ?? cat.Info.Mode, Denied = v.Denied, Note = notes.Count > 0 ? string.Join("; ", notes) : null
        };
    }

    /// <param name="NotYet">not listed at all: too new, in use, still installed</param>
    /// <param name="Denied">listed, but cannot be ticked</param>
    internal readonly record struct Verdict(Inspection Look, string? NotYet, string? Denied);

    /// <summary>Everything that decides whether an item may go. The scan asks, and the deleter asks again.</summary>
    internal static Verdict Judge(CleanContext ctx, LinuxCategory cat, Spot spot, string path, FsStat st, IReadOnlySet<string> mounts, CancellationToken ct)
    {
        if (cat.Info.ManagedByWindows)
            return new(TreeInspector.Inspect(path, null, null, mounts, AnyOwner, ct), null, "needs your password: copy the command");

        var openings = new[] { cat.Opening(spot, path) };
        var guard = ctx.Guard.Check(path, openings);
        if (guard.Allowed) guard = ctx.Guard.CheckLocation(path, mounts);
        var look = TreeInspector.Inspect(path, guard.Allowed ? ctx.Guard : null, openings, mounts, ctx.Env.Uid, ct);
        var notYet = cat.NotYet?.Invoke(ctx, spot, path, look);

        string? denied = !guard.Allowed ? guard.Reason
            : st.IsLink && (!spot.Children || path == spot.Path) ? "is a link to another place: Quick Sweep never follows links"
            : st.Uid != ctx.Env.Uid ? "belongs to another user"
            : st.IsSpecial ? "a socket or pipe: a program may be using it"
            : look.Deny ?? (!cat.RemovesFolder && InRepository(ctx, spot, path) ? "is part of a git repository" : null)
            ?? cat.Refuse?.Invoke(ctx, path);
        if (denied == null && notYet == null && spot.CloseFirst is { } program && Categories.Running(ctx, program))
            denied = $"{program} is running: close it, then scan again";
        if (denied == null && notYet == null && cat.OnlyUnused && ctx.InUseInside(path))
            denied = "a running program uses it: close it, then scan again";
        return new(look, notYet, denied);
    }

    /// <summary>
    /// A cache that is itself a checkout, or sits in one. The settings and data folders and the home folder may be repositories
    /// (dotfiles) without making the caches in them part of the work.
    /// </summary>
    static bool InRepository(CleanContext ctx, Spot spot, string path)
    {
        var env = ctx.Env;
        for (var dir = LinuxEnv.ParentOf(path); dir != "/" && !LinuxEnv.IsUnder(env.Home, dir) && dir != env.Config && dir != env.Data && dir != env.State; dir = LinuxEnv.ParentOf(dir))
        {
            if (TreeInspector.IsRepository(dir)) return true;
            if (dir == env.Cache || (dir == spot.Path && !LinuxEnv.IsUnder(dir, env.Home))) break;
        }
        return false;
    }
}
