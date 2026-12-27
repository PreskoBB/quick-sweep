using QuickSweep.Core;
using Tmds.DBus.Protocol;

namespace QuickSweep.Ui;

/// <summary>The session bus: is there a tray to put an icon in (and does one appear later), and quiet notifications.</summary>
internal sealed class DesktopBus : IDisposable
{
    const string Watcher = "org.kde.StatusNotifierWatcher", WatcherPath = "/StatusNotifierWatcher";
    DBusConnection? _bus;

    public bool HasTrayHost { get; private set; }
    public event Action? TrayChanged;

    public async Task StartAsync()
    {
        try
        {
            var address = DBusAddress.Session;
            if (string.IsNullOrEmpty(address)) return;
            var bus = new DBusConnection(address);
            await bus.ConnectAsync();
            _bus = bus;
            await Watch(new MatchRule { Type = MessageType.Signal, Interface = "org.freedesktop.DBus", Member = "NameOwnerChanged", Arg0 = Watcher });
            await Watch(new MatchRule { Type = MessageType.Signal, Interface = Watcher, Member = "StatusNotifierHostRegistered" });
            await Watch(new MatchRule { Type = MessageType.Signal, Interface = Watcher, Member = "StatusNotifierHostUnregistered" });
            await RefreshAsync();
        }
        catch (Exception e) { Log.Write("session bus: " + e.Message); }
    }

    async Task Watch(MatchRule rule)
        => await _bus!.AddMatchAsync(rule, static (Message m, object? s) => true,
            (Notification<bool> n) => { if (n.HasValue) _ = RefreshAsync(); }, emitOnCapturedContext: false);

    async Task RefreshAsync()
    {
        bool has = false;
        try
        {
            if (_bus != null && await NameHasOwnerAsync(Watcher)) has = await HostRegisteredAsync();
        }
        catch (Exception e) { Log.Write("tray host check: " + e.Message); }
        if (has == HasTrayHost) return;
        HasTrayHost = has;
        Log.Write(has ? "tray host found" : "no tray host");
        TrayChanged?.Invoke();
    }

    Task<bool> NameHasOwnerAsync(string name)
    {
        MessageBuffer Message()
        {
            var w = _bus!.GetMessageWriter();
            w.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "NameHasOwner", "s");
            w.WriteString(name);
            return w.CreateMessage();
        }
        return _bus!.CallMethodAsync(Message(), static (Message m, object? s) => m.GetBodyReader().ReadBool(), null);
    }

    Task<bool> HostRegisteredAsync()
    {
        MessageBuffer Message()
        {
            var w = _bus!.GetMessageWriter();
            w.WriteMethodCallHeader(Watcher, WatcherPath, "org.freedesktop.DBus.Properties", "Get", "ss");
            w.WriteString(Watcher);
            w.WriteString("IsStatusNotifierHostRegistered");
            return w.CreateMessage();
        }
        return _bus!.CallMethodAsync(Message(), static (Message m, object? s) => m.GetBodyReader().ReadVariantValue().GetBool(), null);
    }

    /// <summary>org.freedesktop.Notifications, always without a sound.</summary>
    public async Task NotifyAsync(string title, string text)
    {
        if (_bus == null) return;
        try
        {
            MessageBuffer Message()
            {
                var w = _bus.GetMessageWriter();
                w.WriteMethodCallHeader("org.freedesktop.Notifications", "/org/freedesktop/Notifications", "org.freedesktop.Notifications", "Notify", "susssasa{sv}i");
                w.WriteString("Quick Sweep");
                w.WriteUInt32(0);
                w.WriteString("quicksweep");
                w.WriteString(title);
                w.WriteString(Escape(text));
                w.WriteArray(Array.Empty<string>());
                w.WriteDictionary(new Dictionary<string, VariantValue> { ["suppress-sound"] = VariantValue.Bool(true), ["desktop-entry"] = VariantValue.String("quicksweep") });
                w.WriteInt32(-1);
                return w.CreateMessage();
            }
            await _bus.CallMethodAsync(Message());
        }
        catch (Exception e) { Log.Write("notification not shown: " + e.Message); }
    }

    /// <summary>A notification body may be read as markup.</summary>
    internal static string Escape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    public void Dispose() { _bus?.Dispose(); _bus = null; }
}
