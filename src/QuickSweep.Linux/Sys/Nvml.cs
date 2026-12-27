using System.Runtime.InteropServices;
using System.Text;

namespace QuickSweep.Core;

internal interface INvml
{
    /// <summary>Is the library on this computer? Loads it, but does not touch the card.</summary>
    bool Present { get; }
    /// <summary>One reading of the card at this PCI slot (or the first one). Null with <paramref name="why"/> when NVML refuses.</summary>
    GpuPartial? Read(string? slot, out string why);
    /// <summary>Closes NVML, so the card may sleep.</summary>
    void Release();
}

/// <summary>NVIDIA through libnvidia-ml.so.1, which comes with the driver. Loaded by name, so computers without it run the same build.</summary>
internal sealed unsafe class Nvml : INvml
{
    [StructLayout(LayoutKind.Sequential)] struct Util { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] struct MemoryV1 { public ulong Total, Free, Used; }
    [StructLayout(LayoutKind.Sequential)] struct MemoryV2 { public uint Version; public ulong Total, Reserved, Free, Used; }

    static nint _lib;
    static bool _tried;
    bool _open;
    string _slot = "?", _name = "";
    nint _device;

    public bool Present
    {
        get
        {
            if (!_tried)
            {
                _tried = true;
                if (OperatingSystem.IsLinux() && !NativeLibrary.TryLoad("libnvidia-ml.so.1", out _lib))
                    NativeLibrary.TryLoad("/usr/lib/wsl/lib/libnvidia-ml.so.1", out _lib);
            }
            return _lib != 0;
        }
    }

    static nint Fn(string name) => NativeLibrary.TryGetExport(_lib, name, out var p) ? p : 0;

    public GpuPartial? Read(string? slot, out string why)
    {
        why = "";
        if (!Present) { why = "not available (no NVIDIA driver)"; return null; }
        if (!_open)
        {
            var init = (delegate* unmanaged<int>)Fn("nvmlInit_v2");
            int rc = init == null ? -1 : init();
            if (rc != 0)
            {
                // 18: the library is newer than the running kernel module, which is what a driver update leaves behind
                why = rc == 18 ? "the NVIDIA driver was updated: restart the computer" : rc == 9 ? "the NVIDIA driver is not loaded" : $"NVML could not start (code {rc})";
                return null;
            }
            _open = true; _slot = "?";
        }
        if (_slot != (slot ?? "") && !Select(slot ?? "")) { why = "NVML lists no card"; return null; }

        var d = _device;
        var r = new GpuPartial { Source = "NVML", Name = _name.Length > 0 ? _name : null, TempSensor = "NVML temperature" };
        uint v;
        var temp = (delegate* unmanaged<nint, int, uint*, int>)Fn("nvmlDeviceGetTemperature");
        if (temp != null && temp(d, 0, &v) == 0) r.TempC = v;
        var load = (delegate* unmanaged<nint, Util*, int>)Fn("nvmlDeviceGetUtilizationRates");
        Util u;
        if (load != null && load(d, &u) == 0) r.Load = u.Gpu;
        ReadMemory(d, r);
        var fan = (delegate* unmanaged<nint, uint*, int>)Fn("nvmlDeviceGetFanSpeed");
        if (fan != null && fan(d, &v) == 0) r.FanPct = (int)v;
        var power = (delegate* unmanaged<nint, uint*, int>)Fn("nvmlDeviceGetPowerUsage");
        if (power != null && power(d, &v) == 0) r.PowerW = v / 1000.0;
        var clock = (delegate* unmanaged<nint, int, uint*, int>)Fn("nvmlDeviceGetClockInfo");
        if (clock != null && clock(d, 0, &v) == 0) r.ClockMhz = (int)v;
        var throttle = (delegate* unmanaged<nint, ulong*, int>)Fn("nvmlDeviceGetCurrentClocksThrottleReasons");
        ulong reasons;
        if (throttle != null && throttle(d, &reasons) == 0)
        {
            r.ThrottleReasons = reasons;
            r.ThermalThrottle = (reasons & 0x60) != 0;           // software and hardware thermal slowdown
        }
        return r;
    }

    /// <summary>Version 2 counts what the driver reserves separately, as nvidia-smi does.</summary>
    static void ReadMemory(nint device, GpuPartial r)
    {
        var v2 = (delegate* unmanaged<nint, MemoryV2*, int>)Fn("nvmlDeviceGetMemoryInfo_v2");
        MemoryV2 m2 = new() { Version = (uint)sizeof(MemoryV2) | (2u << 24) };
        if (v2 != null && v2(device, &m2) == 0) { r.VramTotal = (long)m2.Total; r.VramUsed = (long)m2.Used; return; }
        var v1 = (delegate* unmanaged<nint, MemoryV1*, int>)Fn("nvmlDeviceGetMemoryInfo");
        MemoryV1 m1;
        if (v1 != null && v1(device, &m1) == 0) { r.VramTotal = (long)m1.Total; r.VramUsed = (long)m1.Used; }
    }

    bool Select(string slot)
    {
        nint device = 0;
        var byBus = (delegate* unmanaged<byte*, nint*, int>)Fn("nvmlDeviceGetHandleByPciBusId_v2");
        if (slot.Length > 0 && byBus != null)
        {
            var bytes = Encoding.ASCII.GetBytes(slot + "\0");
            fixed (byte* p = bytes) if (byBus(p, &device) != 0) device = 0;
        }
        if (device == 0)
        {
            var byIndex = (delegate* unmanaged<uint, nint*, int>)Fn("nvmlDeviceGetHandleByIndex_v2");
            if (byIndex == null || byIndex(0, &device) != 0) return false;
        }
        _device = device; _slot = slot; _name = "";
        var getName = (delegate* unmanaged<nint, byte*, uint, int>)Fn("nvmlDeviceGetName");
        byte* buffer = stackalloc byte[96];
        if (getName != null && getName(device, buffer, 96) == 0) _name = Marshal.PtrToStringUTF8((nint)buffer) ?? "";
        return true;
    }

    public void Release()
    {
        if (!_open) return;
        _open = false;
        var shutdown = (delegate* unmanaged<int>)Fn("nvmlShutdown");
        if (shutdown != null) shutdown();
    }
}

/// <summary>NVIDIA with its own driver. Authoritative: when it answers completely nothing else runs.</summary>
internal sealed class NvidiaGpuSource : IGpuSource, IDisposable
{
    readonly INvml _nvml;
    readonly GpuPower _power = new();
    string _status = "not used yet";

    public NvidiaGpuSource(INvml? nvml = null) { _nvml = nvml ?? new Nvml(); }
    internal GpuPower Power => _power;
    public string Label => "NVML";
    public bool Authoritative => true;
    public string Status => _status;

    public bool Applies(GpuAdapter? adapter)
    {
        if (adapter != null && adapter.Vendor != GpuVendor.Nvidia) return false;
        if (_nvml.Present) return true;
        _status = "not available (no NVIDIA driver)";
        return false;
    }

    public GpuPartial? Read(GpuAdapter? adapter)
    {
        var card = adapter is { Luid: > 0 } ? DrmCards.Get((int)adapter.Luid - 1) : null;
        if (card?.Driver == "nouveau") { _status = "not used (nouveau driver)"; return null; }
        return _power.Read(card, Label, adapter?.Name, () =>
        {
            var p = _nvml.Read(card?.Slot, out var why);
            _status = p != null ? "ok" : why;
            return p ?? new GpuPartial { Source = Label, Note = "NVIDIA: " + why + "." };
        }, _nvml.Release);
    }

    public void Dispose() => _nvml.Release();
}
