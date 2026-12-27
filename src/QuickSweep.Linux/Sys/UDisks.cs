using Tmds.DBus.Protocol;

namespace QuickSweep.Core;

/// <summary>One drive as UDisks2 tells it, before it is judged.</summary>
internal sealed class UDisksDrive
{
    public string Path = "", Model = "", Serial = "", Revision = "", ConnectionBus = "";
    public long Size;
    public int RotationRate;                 // 0 = does not spin
    public bool Optical;
    /// <summary>Kernel names of the whole-disk block devices ("sda", "nvme0n1").</summary>
    public List<string> Disks = new();
    public AtaHealth? Ata;
    public NvmeHealth? Nvme;
}

internal sealed class AtaHealth
{
    public bool Supported, Enabled, Failing;
    public ulong Updated, PowerOnSeconds;
    public double TemperatureK;
    public List<AtaAttribute> Attributes = new();
}

/// <param name="Unit">of Pretty: 0 unknown, 1 plain, 2 milliseconds, 3 sectors, 4 millikelvin (libatasmart also 6 percent, 7 MB)</param>
internal sealed record AtaAttribute(byte Id, string Name, int Value, int Worst, int Threshold, long Pretty, int Unit);

internal sealed class NvmeHealth
{
    public ulong Updated, PowerOnHours;
    public int TemperatureK;
    public string[] Warnings = Array.Empty<string>();
    /// <summary>The health log: avail_spare, spare_thresh, percent_used, media_errors, total_data_written...</summary>
    public Dictionary<string, long> Log = new();
}

/// <summary>
/// The org.freedesktop.UDisks2 service on the system bus. It reads SMART itself, so no root is needed. Every call says
/// auth.no_user_interaction: a password dialog must never appear by itself.
/// </summary>
internal sealed class UDisksClient : IDisposable
{
    const string Service = "org.freedesktop.UDisks2", Base = "org.freedesktop.UDisks2.";
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    readonly DBusConnection _bus;
    UDisksClient(DBusConnection bus) { _bus = bus; }

    public static UDisksClient Connect(string? address = null)
    {
        var bus = new DBusConnection(address ?? DBusAddress.System ?? "unix:path=/run/dbus/system_bus_socket");
        try { bus.ConnectAsync().AsTask().WaitAsync(Patience).GetAwaiter().GetResult(); }
        catch { bus.Dispose(); throw; }
        return new UDisksClient(bus);
    }

    public void Dispose() => _bus.Dispose();

    // ---- the drives --------------------------------------------------------------------------------------------------

    public List<UDisksDrive> Drives()
    {
        var objects = Call(Method("/org/freedesktop/UDisks2", "org.freedesktop.DBus.ObjectManager", "GetManagedObjects", null), ReadObjects);
        var drives = new Dictionary<string, UDisksDrive>();
        foreach (var (path, interfaces) in objects)
        {
            if (!interfaces.TryGetValue(Base + "Drive", out var p)) continue;
            var d = new UDisksDrive
            {
                Path = path,
                Model = (Text(p, "Vendor") + " " + Text(p, "Model")).Trim(),
                Serial = Text(p, "Serial"),
                Revision = Text(p, "Revision"),
                ConnectionBus = Text(p, "ConnectionBus"),
                Size = (long)Number(p, "Size"),
                RotationRate = p.TryGetValue("RotationRate", out var r) && r.Type == VariantValueType.Int32 ? r.GetInt32() : 0,
                Optical = Flag(p, "Optical")
            };
            if (interfaces.TryGetValue(Base + "Drive.Ata", out var a))
                d.Ata = new AtaHealth
                {
                    Supported = Flag(a, "SmartSupported"), Enabled = Flag(a, "SmartEnabled"), Failing = Flag(a, "SmartFailing"),
                    Updated = Number(a, "SmartUpdated"), PowerOnSeconds = Number(a, "SmartPowerOnSeconds"),
                    TemperatureK = a.TryGetValue("SmartTemperature", out var t) && t.Type == VariantValueType.Double ? t.GetDouble() : 0
                };
            if (interfaces.TryGetValue(Base + "NVMe.Controller", out var n))
                d.Nvme = new NvmeHealth
                {
                    Updated = Number(n, "SmartUpdated"), PowerOnHours = Number(n, "SmartPowerOnHours"), TemperatureK = (int)Number(n, "SmartTemperature"),
                    Warnings = n.TryGetValue("SmartCriticalWarning", out var w) && w.Type == VariantValueType.Array ? w.GetArray<string>() : Array.Empty<string>()
                };
            drives[path] = d;
        }
        foreach (var (_, interfaces) in objects)
        {
            if (!interfaces.TryGetValue(Base + "Block", out var b) || interfaces.ContainsKey(Base + "Partition")) continue;
            if (!b.TryGetValue("Drive", out var owner) || owner.Type != VariantValueType.ObjectPath) continue;
            if (!drives.TryGetValue(owner.GetObjectPathAsString(), out var d) || !b.TryGetValue("Device", out var dev)) continue;
            var file = System.Text.Encoding.UTF8.GetString(dev.GetArray<byte>()).TrimEnd('\0');
            if (file.Length > 0) d.Disks.Add(Host.Leaf(file));
        }
        return drives.Values.ToList();
    }

    /// <summary>Fills in the attributes. When the daemon has none yet it is asked to read them, which may be refused.</summary>
    public void ReadSmart(UDisksDrive d)
    {
        var iface = Base + (d.Ata != null ? "Drive.Ata" : "NVMe.Controller");
        bool fresh = (d.Ata?.Updated ?? d.Nvme?.Updated ?? 0) != 0;
        if (!fresh) Send(Method(d.Path, iface, "SmartUpdate", "a{sv}"));
        var get = Method(d.Path, iface, "SmartGetAttributes", "a{sv}");
        if (d.Ata is { } ata) ata.Attributes = Call(get, ReadAttributes);
        else if (d.Nvme is { } nvme)
        {
            nvme.Log = Call(get, ReadLog);
            if (!fresh) nvme.Updated = 1;
        }
    }

    // ---- wire format ---------------------------------------------------------------------------------------------------

    MessageBuffer Method(string path, string iface, string member, string? signature)
    {
        var w = _bus.GetMessageWriter();
        try
        {
            w.WriteMethodCallHeader(Service, path, iface, member, signature, MessageFlags.None);
            if (signature == "a{sv}") w.WriteDictionary(new Dictionary<string, VariantValue> { ["auth.no_user_interaction"] = VariantValue.Bool(true) });
            return w.CreateMessage();
        }
        finally { w.Dispose(); }
    }

    T Call<T>(MessageBuffer message, MessageValueReader<T> reader) => _bus.CallMethodAsync(message, reader, null).WaitAsync(Patience).GetAwaiter().GetResult();
    void Send(MessageBuffer message) => _bus.CallMethodAsync(message).WaitAsync(Patience).GetAwaiter().GetResult();

    /// <summary>a{oa{sa{sv}}}</summary>
    static List<(string, Dictionary<string, Dictionary<string, VariantValue>>)> ReadObjects(Message m, object? state)
    {
        var list = new List<(string, Dictionary<string, Dictionary<string, VariantValue>>)>();
        var r = m.GetBodyReader();
        var objects = r.ReadDictionaryStart();
        while (r.HasNext(objects))
        {
            r.AlignStruct();
            var path = r.ReadObjectPathAsString();
            var interfaces = new Dictionary<string, Dictionary<string, VariantValue>>();
            var inner = r.ReadDictionaryStart();
            while (r.HasNext(inner))
            {
                r.AlignStruct();
                var name = r.ReadString();
                interfaces[name] = r.ReadDictionaryOfStringToVariantValue();
            }
            list.Add((path, interfaces));
        }
        return list;
    }

    /// <summary>a(ysqiiixia{sv}): id, name, flags, value, worst, threshold, pretty, unit, more.</summary>
    static List<AtaAttribute> ReadAttributes(Message m, object? state)
    {
        var list = new List<AtaAttribute>();
        var r = m.GetBodyReader();
        var array = r.ReadArrayStart(DBusType.Struct);
        while (r.HasNext(array))
        {
            r.AlignStruct();
            byte id = r.ReadByte();
            var name = r.ReadString();
            r.ReadUInt16();
            int value = r.ReadInt32(), worst = r.ReadInt32(), threshold = r.ReadInt32();
            long pretty = r.ReadInt64();
            int unit = r.ReadInt32();
            r.ReadDictionaryOfStringToVariantValue();
            list.Add(new AtaAttribute(id, name, value, worst, threshold, pretty, unit));
        }
        return list;
    }

    /// <summary>a{sv} with numbers of several widths (and one array, which is not needed).</summary>
    static Dictionary<string, long> ReadLog(Message m, object? state)
    {
        var log = new Dictionary<string, long>();
        var r = m.GetBodyReader();
        foreach (var (key, v) in r.ReadDictionaryOfStringToVariantValue())
        {
            long? n = v.Type switch
            {
                VariantValueType.Byte => v.GetByte(), VariantValueType.UInt16 => v.GetUInt16(), VariantValueType.Int32 => v.GetInt32(),
                VariantValueType.UInt32 => v.GetUInt32(), VariantValueType.Int64 => v.GetInt64(),
                VariantValueType.UInt64 => (long)Math.Min(v.GetUInt64(), long.MaxValue), _ => null
            };
            if (n != null) log[key] = n.Value;
        }
        return log;
    }

    static string Text(Dictionary<string, VariantValue> p, string key) => p.TryGetValue(key, out var v) && v.Type == VariantValueType.String ? v.GetString().Trim() : "";
    static bool Flag(Dictionary<string, VariantValue> p, string key) => p.TryGetValue(key, out var v) && v.Type == VariantValueType.Bool && v.GetBool();
    static ulong Number(Dictionary<string, VariantValue> p, string key) => !p.TryGetValue(key, out var v) ? 0 : v.Type switch
    {
        VariantValueType.UInt64 => v.GetUInt64(), VariantValueType.UInt32 => v.GetUInt32(), VariantValueType.UInt16 => v.GetUInt16(),
        VariantValueType.Int64 => (ulong)Math.Max(0, v.GetInt64()), VariantValueType.Int32 => (ulong)Math.Max(0, v.GetInt32()), _ => 0
    };
}
