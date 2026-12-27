using System.Diagnostics;
using QuickSweep.Core;
using Tmds.DBus.Protocol;
using Xunit;

namespace QuickSweep.Linux.Tests.SystemParts;

public sealed class LinuxBusFactAttribute : FactAttribute
{
    public LinuxBusFactAttribute() { if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/dbus-daemon")) Skip = "needs Linux with dbus-daemon"; }
}

/// <summary>
/// The wire format, over a real message bus: a stand-in org.freedesktop.UDisks2 on a private dbus-daemon answers with the types of the
/// daemon's interface file (data/org.freedesktop.UDisks2.xml): a{oa{sa{sv}}}, a(ysqiiixia{sv}) and a{sv}.
/// </summary>
[Collection("system")]
public class UDisksBusTests : IDisposable
{
    readonly Fixture _f = new();
    Process? _bus;

    public void Dispose()
    {
        DriveHealth.BusAddress = null;
        try { _bus?.Kill(); _bus?.WaitForExit(5000); } catch { }
        _f.Dispose();
    }

    const string Root = "/org/freedesktop/UDisks2", Prefix = "org.freedesktop.UDisks2.";

    sealed class FakeUDisks : IPathMethodHandler
    {
        public readonly List<string> Calls = new();
        public bool RefuseSmart;
        public ulong Updated = 1;
        public string Path => Root;
        public bool HandlesChildPaths => true;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            var m = context.Request;
            var path = m.PathAsString!;
            var member = m.MemberAsString!;
            if (member != "GetManagedObjects")
            {
                var options = m.GetBodyReader().ReadDictionaryOfStringToVariantValue();
                Calls.Add($"{member} {path[(path.LastIndexOf('/') + 1)..]} silent={options.TryGetValue("auth.no_user_interaction", out var v) && v.GetBool()}");
            }
            switch (member)
            {
                case "GetManagedObjects": Objects(context); break;
                case "SmartUpdate": { using var w = context.CreateReplyWriter(null); context.Reply(w.CreateMessage()); break; }
                case "SmartGetAttributes" when RefuseSmart: context.ReplyError(Prefix + "Error.NotAuthorized", "Not authorized to perform operation"); break;
                case "SmartGetAttributes" when path.EndsWith("SSD"): Ata(context); break;
                case "SmartGetAttributes": Nvme(context); break;
                default: context.ReplyUnknownMethodError(); break;
            }
            return default;
        }

        static void Object(ref MessageWriter w, string path, params (string iface, Dictionary<string, VariantValue> props)[] interfaces)
        {
            w.WriteDictionaryEntryStart();
            w.WriteObjectPath(path);
            var inner = w.WriteDictionaryStart();
            foreach (var (iface, props) in interfaces)
            {
                w.WriteDictionaryEntryStart();
                w.WriteString(iface);
                w.WriteDictionary(props);
            }
            w.WriteDictionaryEnd(inner);
        }

        static void Row(ref MessageWriter w, byte id, string name, int value, int threshold, long pretty, int unit)
        {
            w.WriteStructureStart();
            w.WriteByte(id); w.WriteString(name); w.WriteUInt16(3);
            w.WriteInt32(value); w.WriteInt32(value); w.WriteInt32(threshold);
            w.WriteInt64(pretty); w.WriteInt32(unit);
            w.WriteDictionary(new Dictionary<string, VariantValue>());
        }

        static void Objects(MethodContext context)
        {
            var w = context.CreateReplyWriter("a{oa{sa{sv}}}");
            var objects = w.WriteDictionaryStart();
            Dictionary<string, VariantValue> Drive(string model, int rpm, string bus = "") => new()
            {
                ["Vendor"] = VariantValue.String(""), ["Model"] = VariantValue.String(model), ["Serial"] = VariantValue.String("S-" + model), ["Revision"] = VariantValue.String("1.0"),
                ["ConnectionBus"] = VariantValue.String(bus), ["Size"] = VariantValue.UInt64(500_107_862_016), ["RotationRate"] = VariantValue.Int32(rpm), ["Optical"] = VariantValue.Bool(false)
            };
            Dictionary<string, VariantValue> Block(string device, string drive) => new()
            {
                ["Device"] = VariantValue.Array(System.Text.Encoding.UTF8.GetBytes(device + "\0")), ["Drive"] = VariantValue.ObjectPath(new ObjectPath(drive))
            };
            Object(ref w, Root + "/Manager", (Prefix + "Manager", new() { ["Version"] = VariantValue.String("2.12.0") }));
            Object(ref w, Root + "/drives/SSD", (Prefix + "Drive", Drive("Sample SSD", 0)), (Prefix + "Drive.Ata", new()
            {
                ["SmartSupported"] = VariantValue.Bool(true), ["SmartEnabled"] = VariantValue.Bool(true), ["SmartFailing"] = VariantValue.Bool(false),
                ["SmartUpdated"] = VariantValue.UInt64(1766700000), ["SmartPowerOnSeconds"] = VariantValue.UInt64(36000), ["SmartTemperature"] = VariantValue.Double(307.15)
            }));
            Object(ref w, Root + "/drives/NVME", (Prefix + "Drive", Drive("Sample NVMe", 0)), (Prefix + "NVMe.Controller", new()
            {
                ["SmartUpdated"] = VariantValue.UInt64(0), ["SmartPowerOnHours"] = VariantValue.UInt64(812), ["SmartTemperature"] = VariantValue.UInt16(311),
                ["SmartCriticalWarning"] = VariantValue.Array(new[] { "degraded" })
            }));
            Object(ref w, Root + "/drives/HDD", (Prefix + "Drive", Drive("Sample HDD", 7200)), (Prefix + "Drive.Ata", new() { ["SmartSupported"] = VariantValue.Bool(true), ["SmartEnabled"] = VariantValue.Bool(true) }));
            Object(ref w, Root + "/drives/DVD", (Prefix + "Drive", new() { ["Optical"] = VariantValue.Bool(true), ["Size"] = VariantValue.UInt64(0), ["Model"] = VariantValue.String("DVD") }));
            Object(ref w, Root + "/block_devices/nvme0n1", (Prefix + "Block", Block("/dev/nvme0n1", Root + "/drives/NVME")));
            Object(ref w, Root + "/block_devices/sda", (Prefix + "Block", Block("/dev/sda", Root + "/drives/SSD")));
            Object(ref w, Root + "/block_devices/sda1", (Prefix + "Block", Block("/dev/sda1", Root + "/drives/SSD")), (Prefix + "Partition", new() { ["Number"] = VariantValue.UInt32(1) }));
            Object(ref w, Root + "/block_devices/sdb", (Prefix + "Block", Block("/dev/sdb", Root + "/drives/HDD")));
            w.WriteDictionaryEnd(objects);
            context.Reply(w.CreateMessage());
            w.Dispose();
        }

        static void Ata(MethodContext context)
        {
            var w = context.CreateReplyWriter("a(ysqiiixia{sv})");
            var array = w.WriteArrayStart(DBusType.Struct);
            Row(ref w, 5, "reallocated-sector-count", 100, 10, 0, 3);
            Row(ref w, 9, "power-on-hours", 99, -1, 4180L * 3_600_000, 2);
            Row(ref w, 194, "temperature-celsius-2", 66, -1, 307150, 4);
            w.WriteArrayEnd(array);
            context.Reply(w.CreateMessage());
            w.Dispose();
        }

        static void Nvme(MethodContext context)
        {
            using var w = context.CreateReplyWriter("a{sv}");
            w.WriteDictionary(new Dictionary<string, VariantValue>
            {
                ["avail_spare"] = VariantValue.Byte(100), ["spare_thresh"] = VariantValue.Byte(10), ["percent_used"] = VariantValue.Byte(3),
                ["total_data_written"] = VariantValue.UInt64(41_500_000_000_000), ["media_errors"] = VariantValue.UInt64(0),
                ["temp_sensors"] = VariantValue.Array(new ushort[] { 311, 320, 0 }), ["wctemp"] = VariantValue.UInt16(354), ["warning_temp_time"] = VariantValue.UInt32(0)
            });
            context.Reply(w.CreateMessage());
        }
    }

    async Task<(FakeUDisks fake, DBusConnection server)> Serve(FakeUDisks fake)
    {
        var psi = new ProcessStartInfo("/usr/bin/dbus-daemon") { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var a in new[] { "--session", "--nofork", "--print-address" }) psi.ArgumentList.Add(a);
        _bus = Process.Start(psi)!;
        var address = (await _bus.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)))!;
        var server = new DBusConnection(address);
        await server.ConnectAsync();
        server.AddMethodHandler(fake);
        Assert.True(await server.TryRequestNameAsync("org.freedesktop.UDisks2", RequestNameOptions.Default));
        DriveHealth.BusAddress = address;
        return (fake, server);
    }

    [LinuxBusFact]
    public async Task DrivesAndTheirHealthComeOverTheBus()
    {
        var (fake, server) = await Serve(new FakeUDisks());
        using var _ = server;
        var list = await Task.Run(() => DriveHealth.ReadAll(includeHdd: false));

        Assert.Equal(new[] { "Sample NVMe", "Sample SSD", "Sample HDD" }, list.Select(d => d.Model));
        Assert.Equal(new[] { 0, 1, 2 }, list.Select(d => d.Number));

        var nvme = list[0];
        Assert.Null(nvme.Error);
        Assert.Equal(("NVMe", 38.0, 97.0, 812L, 41.5), (nvme.Bus, nvme.TempC!.Value, nvme.LifeLeftPct!.Value, nvme.PowerOnHours!.Value, nvme.WrittenTb!.Value));
        Assert.Equal(HealthState.Critical, nvme.State);
        Assert.Contains(nvme.Findings, f => f.Contains("internal errors"));

        var ssd = list[1];
        Assert.Null(ssd.Error);
        Assert.Equal((34.0, 4180L, 0L, HealthState.Good), (ssd.TempC!.Value, ssd.PowerOnHours!.Value, ssd.Reallocated!.Value, ssd.State));
        Assert.Equal("S-Sample SSD", ssd.Serial);

        Assert.StartsWith("skipped", list[2].Error);
        // only the drive whose data was never read is asked to read it, and no call may ever open a password dialog
        Assert.Equal(new[] { "SmartUpdate NVME silent=True", "SmartGetAttributes NVME silent=True", "SmartGetAttributes SSD silent=True" }, fake.Calls);
    }

    [LinuxBusFact]
    public async Task ARefusalIsSaidInPlainWords()
    {
        var (_, server) = await Serve(new FakeUDisks { RefuseSmart = true });
        using var s = server;
        var list = await Task.Run(() => DriveHealth.ReadAll(includeHdd: false));
        Assert.Equal("reading it needs a password on this computer", list[1].Error);
        Assert.Equal(HealthState.Unknown, list[1].State);
    }

    [LinuxBusFact]
    public async Task ABusWithoutUDisksSaysSo()
    {
        var psi = new ProcessStartInfo("/usr/bin/dbus-daemon") { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var a in new[] { "--session", "--nofork", "--print-address" }) psi.ArgumentList.Add(a);
        _bus = Process.Start(psi)!;
        DriveHealth.BusAddress = await _bus.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
        _f.File("/sys/block/sda/size", "1000\n");
        var list = await Task.Run(() => DriveHealth.ReadAll(includeHdd: true));
        Assert.Contains("udisks2", Assert.Single(list).Error);
    }
}
