using System.Globalization;
using System.Text.RegularExpressions;

namespace QuickSweep.Core;

/// <summary>One graphics card as the kernel lists it under /sys/class/drm.</summary>
/// <param name="Dir">/sys/class/drm/cardN</param>
/// <param name="Device">the PCI device folder below it</param>
/// <param name="Slot">"0000:01:00.0"; empty for a card that is not on PCI</param>
/// <param name="BootVga">the card the screen started on</param>
internal sealed record DrmCard(int Index, string Dir, string Device, string Driver, uint VendorId, uint DeviceId, string Slot, bool BootVga);

internal static class DrmCards
{
    public static List<DrmCard> List()
    {
        var list = new List<DrmCard>();
        foreach (var name in Host.Dirs("/sys/class/drm"))
            if (name.StartsWith("card") && int.TryParse(name.AsSpan(4), out int i) && Get(i) is { } c)
                list.Add(c);
        return list.OrderBy(c => c.Index).ToList();
    }

    public static DrmCard? Get(int index)
    {
        var dir = "/sys/class/drm/card" + index;
        var device = dir + "/device";
        var uevent = Host.ReadText(device + "/uevent", 8192);
        if (uevent == null) return null;
        string driver = "", slot = ""; uint vendor = 0, id = 0;
        foreach (var line in uevent.Split('\n'))
        {
            if (line.StartsWith("DRIVER=")) driver = line[7..].Trim();
            else if (line.StartsWith("PCI_SLOT_NAME=")) slot = line[14..].Trim();
            else if (line.StartsWith("PCI_ID=") && line[7..].Trim().Split(':') is { Length: 2 } ids)
            {
                uint.TryParse(ids[0], NumberStyles.HexNumber, null, out vendor);
                uint.TryParse(ids[1], NumberStyles.HexNumber, null, out id);
            }
        }
        if (vendor == 0) { vendor = Hex(Host.Read1(device + "/vendor")); id = Hex(Host.Read1(device + "/device")); }
        if (vendor == 0) return null;      // not a PCI card: the firmware's picture (simpledrm), a virtual one (vgem, vkms), a USB display
        return new DrmCard(index, dir, device, driver, vendor, id, slot, Host.Read1(device + "/boot_vga") == "1");
    }

    static uint Hex(string? s) => s != null && s.StartsWith("0x") && uint.TryParse(s.AsSpan(2), NumberStyles.HexNumber, null, out var v) ? v : 0;

    /// <summary>The card's hwmon folder, if its driver has one.</summary>
    public static string? Hwmon(DrmCard c)
        => Host.Dirs(c.Device + "/hwmon").FirstOrDefault(h => h.StartsWith("hwmon")) is { } h ? c.Device + "/hwmon/" + h : null;
}

/// <summary>Names of cards from the pci.ids list that distributions ship.</summary>
internal static class PciIds
{
    static readonly string[] Files = { "/usr/share/hwdata/pci.ids", "/usr/share/misc/pci.ids", "/usr/share/pci.ids" };
    static readonly Dictionary<(uint, uint), string?> Cache = new();
    static int _version = -1;

    public static string? Device(uint vendor, uint device)
    {
        lock (Cache)
        {
            if (_version != Host.Version) { Cache.Clear(); _version = Host.Version; }
            if (Cache.TryGetValue((vendor, device), out var known)) return known;
            var text = Files.Select(f => Host.ReadText(f, 16_000_000)).FirstOrDefault(t => t != null);
            return Cache[(vendor, device)] = text == null ? null : Find(text, vendor, device);
        }
    }

    /// <summary>"1002  Advanced Micro Devices..." then "\t73bf  Navi 21 [Radeon RX 6800/6800 XT / 6900 XT]".</summary>
    internal static string? Find(string text, uint vendor, uint device)
    {
        string v = vendor.ToString("x4"), d = device.ToString("x4");
        bool inside = false;
        foreach (var line in text.Split('\n'))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] != '\t')
            {
                if (inside) break;
                inside = line.StartsWith(v + " ");
                continue;
            }
            if (inside && line.Length > 5 && line[1] != '\t' && line.AsSpan(1, 4).SequenceEqual(d)) return line[5..].Trim();
        }
        return null;
    }
}

/// <summary>The graphics cards of this computer. <see cref="GpuAdapter.Luid"/> is the card number plus one, which the sources read back.</summary>
public sealed class LinuxGpuLister : IGpuAdapterLister
{
    public IReadOnlyList<GpuAdapter> List()
    {
        var list = new List<GpuAdapter>();
        foreach (var c in DrmCards.List())
        {
            var vendor = GpuChooser.VendorFromPci(c.VendorId);
            var name = Name(c, vendor);
            long vram = Host.ReadLong(c.Device + "/mem_info_vram_total") ?? 0;
            // Intel's own graphics always sits at 00:02.0; a card of theirs does not
            bool integrated = vendor switch
            {
                GpuVendor.Intel => c.Slot.EndsWith(":00:02.0"),
                GpuVendor.Amd => GpuChooser.LooksIntegrated(name, vendor),
                _ => false
            };
            list.Add(new GpuAdapter(name, vendor, c.Index + 1, vram, 0, false, integrated));
        }
        return list;
    }

    internal static string Name(DrmCard c, GpuVendor vendor)
    {
        if (c.Driver == "nvidia" && NvidiaModel(c.Slot) is { } nv) return nv;
        if (Host.Read1(c.Device + "/product_name") is { Length: > 0 } product) return product;
        var maker = vendor switch { GpuVendor.Nvidia => "NVIDIA", GpuVendor.Amd => "AMD", GpuVendor.Intel => "Intel", _ => "" };
        if (PciIds.Device(c.VendorId, c.DeviceId) is { } full)
        {
            // the name people know is in the square brackets
            var m = Regex.Match(full, @"\[([^\]]+)\]");
            var short_ = m.Success ? m.Groups[1].Value : full;
            return maker.Length == 0 || short_.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? short_ : maker + " " + short_;
        }
        if (c.VendorId == 0) return c.Driver.Length > 0 ? c.Driver + " graphics" : "Graphics";
        return $"{(maker.Length > 0 ? maker + " " : "")}GPU {c.VendorId:x4}:{c.DeviceId:x4}";
    }

    /// <summary>NVIDIA's driver says the model itself: /proc/driver/nvidia/gpus/*/information.</summary>
    static string? NvidiaModel(string slot)
    {
        foreach (var gpu in Host.Dirs("/proc/driver/nvidia/gpus"))
        {
            var info = Host.ReadText($"/proc/driver/nvidia/gpus/{gpu}/information", 8192);
            if (info == null) continue;
            string? model = null, bus = null;
            foreach (var line in info.Split('\n'))
            {
                if (line.StartsWith("Model:")) model = line[6..].Trim();
                else if (line.StartsWith("Bus Location:")) bus = line[13..].Trim();
            }
            if (model != null && string.Equals(bus, slot, StringComparison.OrdinalIgnoreCase)) return model;
        }
        return null;
    }
}
