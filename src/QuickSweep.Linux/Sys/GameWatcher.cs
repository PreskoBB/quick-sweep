using QuickSweep.Native;

namespace QuickSweep.Core;

/// <summary>
/// A game: a process of Steam (native or Proton), Heroic, Lutris, Bottles, itch, Prism Launcher... or below a folder from the settings
/// (see <see cref="Games"/>). The session ends when the game's processes are gone: the launch wrapper for Steam and Lutris, otherwise the
/// processes in the game's folder. There is no list of windows that works on every desktop, so nothing is guessed from fullscreen.
/// </summary>
public sealed class GameWatcher
{
    readonly AppSettings _s;
    GameInfo? _current;
    string _key = "";
    (int pid, long start)? _root;

    public GameWatcher(AppSettings s) { _s = s; }
    public GameInfo? Current => _current;
    public event Action<GameInfo>? Started;
    public event Action<GameInfo>? Ended;

    public void Tick(List<ProcInfo> procs, double gpuLoad)
    {
        var games = Games.Find(procs, _s);
        if (_current != null)
        {
            bool alive = _root is { } r
                ? procs.Any(p => p.Pid == r.pid && p.CreateTime == r.start)
                : games.Any(g => g.Key == _key);
            if (alive) return;
            var ended = _current;
            _current = null; _root = null;
            Ended?.Invoke(ended);
        }
        if (games.Count == 0) return;
        var game = games[0];
        _key = game.Key;
        _root = game.Root is { } root ? (root.Pid, root.CreateTime) : null;
        _current = new GameInfo
        {
            Name = game.Name, ExeName = game.Exe, Path = game.Path,
            Pid = game.Main.Pid, CreateTime = game.Main.CreateTime, Started = DateTime.Now
        };
        Log.Write($"game started: {_current.Name} ({_current.ExeName}, pid {_current.Pid})");
        Started?.Invoke(_current);
    }
}

/// <summary>Not on Linux: a normal user may lower a priority but not raise it again, and Feral GameMode does this properly.</summary>
public sealed class GameMode
{
    public GameMode(AppSettings s) { }
    public bool Watching => false;
    public int TotalLowered => 0;
    public IReadOnlyList<string> Log => Array.Empty<string>();
    public event Action<string, string>? Kicked { add { } remove { } }
    public void GameStarted() { }
    public void GameEnded() { }
    public void Tick(Telemetry t, List<ProcInfo> procs, CpuTracker cpu, double? readyPct, int gamePid) { }
    public void RestoreAll(string reason) { }
}
