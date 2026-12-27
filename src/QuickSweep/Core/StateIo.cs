using System.Text.Json;
using QuickSweep.Native;

namespace QuickSweep.Core;

public static class Log
{
    static readonly object L = new();
    static long _bytes = -1;
    static bool _notesFlushed;
    /// <summary>Extra diagnostics (tray messages, flyout open/close reasons) when QUICKSWEEP_TRACE is set.</summary>
    public static readonly bool Trace = Environment.GetEnvironmentVariable("QUICKSWEEP_TRACE") is { Length: > 0 };

    public static void Write(string msg)
    {
        try
        {
            lock (L)
            {
                if (!_notesFlushed)
                {
                    _notesFlushed = true;
                    foreach (var n in Paths.TakeNotes()) Append(n);
                    if (Paths.Refused != null) Append("STATE FOLDER REFUSED: " + Paths.Refused);
                }
                Append(msg);
            }
        }
        catch { }
    }

    static void Append(string msg)
    {
        if (!Paths.Writable)
        {
            // there is no trusted state folder; leave the reason where the user can read it
            StateFolder.NoteRefusal(msg);
            return;
        }
        if (_bytes < 0) _bytes = SafeIo.LengthOrZero(Paths.File("quicksweep.log"));
        if (_bytes > 400_000) { StateIo.Rotate("quicksweep.log"); _bytes = 0; }
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}{Environment.NewLine}";
        if (StateIo.AppendText("quicksweep.log", line)) _bytes += line.Length;
    }
}

/// <summary>All reads and writes of the state folder: no-follow, verified, and disabled when the folder is not trusted.</summary>
public static class StateIo
{
    [ThreadStatic] static string? _why;
    public static string LastWhy => _why ?? "";

    static string P(string name) => Path.Combine(Paths.Data, name);

    public static string? ReadText(string name, int maxBytes = 8_000_000)
    {
        _why = null;
        if (!Paths.Writable) { _why = Paths.Refused; return null; }
        var r = SafeIo.TryReadSmall(P(name), maxBytes, out var text, out var why);
        if (r == ReadResult.Ok) return text;
        if (r == ReadResult.Rejected) _why = why;
        return null;
    }

    static bool EnsureFolder(string name)
    {
        var dir = Path.GetDirectoryName(P(name));
        try { if (dir != null) Directory.CreateDirectory(dir); return true; }
        catch (Exception e) { _why = e.Message; return false; }
    }

    public static bool WriteText(string name, string text)
    {
        _why = null;
        if (!Paths.Writable) { _why = Paths.Refused; return false; }
        if (!EnsureFolder(name)) return false;
        bool ok = SafeIo.TryWriteText(P(name), text, append: false, out var why);
        if (!ok) _why = why;
        return ok;
    }

    public static bool AppendText(string name, string text)
    {
        _why = null;
        if (!Paths.Writable) { _why = Paths.Refused; return false; }
        if (!EnsureFolder(name)) return false;
        bool ok = SafeIo.TryWriteText(P(name), text, append: true, out var why);
        if (!ok) _why = why;
        return ok;
    }

    public static bool Delete(string name)
    {
        _why = null;
        if (!Paths.Writable) { _why = Paths.Refused; return false; }
        bool ok = SafeIo.TryDelete(P(name), out var why);
        if (!ok) _why = why;
        return ok;
    }

    /// <summary>Rename <paramref name="from"/> over <paramref name="to"/> (both names in the state folder).</summary>
    public static bool Replace(string from, string to)
    {
        _why = null;
        if (!Paths.Writable) { _why = Paths.Refused; return false; }
        bool ok = SafeIo.TryReplace(P(from), P(to), out var why);
        if (!ok) _why = why;
        return ok;
    }

    public static bool Rotate(string name) => Replace(name, name + ".old");
}

public static class JsonStore
{
    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static T Load<T>(string file) where T : new()
    {
        try
        {
            var text = StateIo.ReadText(file);
            if (text != null) return JsonSerializer.Deserialize<T>(text, Opt) ?? new T();
        }
        catch (Exception e) { Log.Write($"load {file} failed: {e.Message}"); }
        return new T();
    }

    public static void Save<T>(string file, T value)
    {
        try
        {
            var tmp = file + ".tmp";
            if (!StateIo.WriteText(tmp, JsonSerializer.Serialize(value, Opt)) || !StateIo.Replace(tmp, file))
                Log.Write($"save {file} refused: {StateIo.LastWhy}");
        }
        catch (Exception e) { Log.Write($"save {file} failed: {e.Message}"); }
    }
}
