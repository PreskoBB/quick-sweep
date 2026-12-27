using System.Net.Sockets;
using System.Text;
using QuickSweep.Core;

namespace QuickSweep.Ui;

/// <summary>What a second start may ask of the running instance: show the main window, or one known page. Nothing else.</summary>
internal static class OpenRequest
{
    public const int MaxBytes = 64;

    public static IEnumerable<string> Keys => PageKeys.BuiltIn.Concat(Modules.All.Select(m => m.Key));     // lazy: a built-in key loads no module

    /// <returns>"" for the main window, a page key, or null when the request is to be ignored</returns>
    public static string? Parse(string content)
    {
        var t = content.Trim();
        if (t.Length == 0) return "";
        if (t.Length > 24) return null;
        foreach (var k in Keys) if (string.Equals(t, k, StringComparison.Ordinal)) return k;
        return null;
    }
}

/// <summary>One instance per session: a lock file and a socket in the runtime folder.</summary>
internal static class SingleInstance
{
    static FileStream? _lock;
    static Socket? _server;

    /// <summary>The session's runtime folder; tests point it elsewhere.</summary>
    internal static string? FolderOverride;
    static string Folder => FolderOverride ?? Paths.Runtime;
    static string LockFile => Path.Combine(Folder, "instance.lock");
    static string SocketFile => Path.Combine(Folder, "open.sock");

    /// <summary>False when another instance holds the lock. A folder that cannot be used means running without the hand-over.</summary>
    public static bool TryAcquire()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            _lock = new FileStream(LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException) when (File.Exists(LockFile)) { return false; }
        catch (Exception e) { Log.Write("single instance not available: " + e.Message); }
        return true;
    }

    /// <summary>Hands <paramref name="key"/> to the running instance; it may still be starting.</summary>
    public static bool Send(string key)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            try
            {
                using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                s.Connect(new UnixDomainSocketEndPoint(SocketFile));
                s.Send(Encoding.UTF8.GetBytes(key));
                s.Shutdown(SocketShutdown.Both);
                return true;
            }
            catch (SocketException) when (DateTime.UtcNow < until) { Thread.Sleep(200); }
            catch (Exception e) { Log.Write("the running instance did not answer: " + e.Message); return false; }
        }
    }

    /// <summary>Only the instance that holds the lock calls this. <paramref name="open"/> runs on the listener thread.</summary>
    public static void Listen(Action<string> open)
    {
        if (_lock == null) return;
        try
        {
            File.Delete(SocketFile);       // left behind by an instance that was killed; we hold the lock
            var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            server.Bind(new UnixDomainSocketEndPoint(SocketFile));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(SocketFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            server.Listen(4);
            _server = server;
            new Thread(() => Accept(server, open)) { IsBackground = true, Name = "QuickSweep.Open" }.Start();
        }
        catch (Exception e) { Log.Write("single instance: cannot listen: " + e.Message); }
    }

    static void Accept(Socket server, Action<string> open)
    {
        var buffer = new byte[OpenRequest.MaxBytes + 1];
        while (true)
        {
            Socket client;
            try { client = server.Accept(); }
            catch { return; }     // closed on exit
            try
            {
                using (client)
                {
                    client.ReceiveTimeout = 1000;
                    int n = 0, r;
                    while (n < buffer.Length && (r = client.Receive(buffer, n, buffer.Length - n, SocketFlags.None)) > 0) n += r;
                    var key = n > OpenRequest.MaxBytes ? null : OpenRequest.Parse(Encoding.UTF8.GetString(buffer, 0, n));
                    if (key == null) Log.Write("request socket: ignored an unknown request");
                    else open(key);
                }
            }
            catch (Exception e) { Log.Write("request socket: " + e.Message); }
        }
    }

    public static void Release()
    {
        if (_server != null)
        {
            try { _server.Close(); File.Delete(SocketFile); } catch { }
            _server = null;
        }
        _lock?.Dispose();
        _lock = null;
    }
}
