using System.Runtime.InteropServices;
using System.Globalization;
using System.Text;

namespace QuickSweep.Core;

/// <summary>
/// SMART through the classic IOCTLs on \\.\PhysicalDriveN (needs admin). Reads the attribute table and thresholds of
/// SATA drives and judges them: pre-fail thresholds, reallocated/pending/uncorrectable sectors, SSD wear, temperature.
/// NVMe and USB-bridged drives are listed without SMART.
/// </summary>
public static unsafe partial class DriveHealth
{
    const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000, FILE_SHARE_RW = 3, OPEN_EXISTING = 3;
    const uint IOCTL_ATA_PASS_THROUGH = 0x4D02C, IOCTL_STORAGE_QUERY_PROPERTY = 0x2D1400, IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x2D1080, SMART_RCV_DRIVE_DATA = 0x7C088, IOCTL_DISK_GET_LENGTH_INFO = 0x7405C;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern nint CreateFileW(string name, uint access, uint share, nint sec, uint disp, uint flags, nint tmpl);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(nint h, uint code, void* inBuf, uint inSize, void* outBuf, uint outSize, out uint ret, nint ov);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);

    public static List<DriveReport> ReadAll(bool includeHdd, Func<DriveReport, bool>? skip = null)
    {
        if (Demo.On) return Demo.Health();
        var list = new List<DriveReport>();
        var letters = LettersByDisk();
        for (int n = 0; n < 16; n++)
        {
            var h = CreateFileW($@"\\.\PhysicalDrive{n}", GENERIC_READ | GENERIC_WRITE, FILE_SHARE_RW, 0, OPEN_EXISTING, 0, 0);
            int err = Marshal.GetLastWin32Error();
            if (h == -1 || h == 0)
            {
                if (err == 5) { if (list.Count == 0) list.Add(new DriveReport { Model = "Drives", Error = "needs admin rights" }); break; }
                continue;   // no disk with this number
            }
            try
            {
                var d = new DriveReport { Number = n };
                if (letters.TryGetValue(n, out var ls)) d.Letters = ls;
                Describe(h, d);
                if (!d.IsSsd && !includeHdd && d.Error == null) { d.Error = "skipped (hard disk: checked when you open this page)"; list.Add(d); continue; }
                if (d.Bus.Contains("NVMe", StringComparison.OrdinalIgnoreCase)) d.Error = "NVMe health is not read by this version";
                else if (d.Bus.Contains("USB", StringComparison.OrdinalIgnoreCase)) d.Error = "USB drive: SMART passthrough not supported";
                else ReadSmart(h, d);
                Evaluate(d);
                list.Add(d);
            }
            finally { CloseHandle(h); }
        }
        return list;
    }

    // ---- device description --------------------------------------------------------
    static void Describe(nint h, DriveReport d)
    {
        byte* q = stackalloc byte[12];
        for (int i = 0; i < 12; i++) q[i] = 0;
        byte* buf = stackalloc byte[1024];
        // StorageDeviceProperty (0), PropertyStandardQuery (0)
        if (DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, q, 12, buf, 1024, out uint ret, 0) && ret > 40)
        {
            uint vOff = *(uint*)(buf + 12), pOff = *(uint*)(buf + 16), rOff = *(uint*)(buf + 20), sOff = *(uint*)(buf + 24);
            int bus = *(int*)(buf + 28);
            string Str(uint off) => off == 0 || off >= 1024 ? "" : Marshal.PtrToStringAnsi((nint)(buf + off))?.Trim() ?? "";
            string vendor = Str(vOff), prod = Str(pOff);
            d.Model = (vendor + " " + prod).Trim();
            d.Firmware = Str(rOff); d.Serial = Str(sOff);
            d.Bus = bus switch { 1 => "SCSI", 2 => "ATAPI", 3 => "ATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 11 => "SATA", 12 => "SD", 17 => "NVMe", _ => $"bus {bus}" };
        }
        // seek penalty: no penalty = SSD (StorageDeviceSeekPenaltyProperty = 7)
        for (int i = 0; i < 12; i++) q[i] = 0;
        *(int*)q = 7;
        byte* sp = stackalloc byte[16];
        if (DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, q, 12, sp, 16, out ret, 0) && ret >= 9) d.IsSsd = sp[8] == 0;
        long len;
        if (DeviceIoControl(h, IOCTL_DISK_GET_LENGTH_INFO, null, 0, &len, 8, out ret, 0)) d.SizeBytes = len;
    }

    static Dictionary<int, List<string>> LettersByDisk()
    {
        var map = new Dictionary<int, List<string>>();
        foreach (var dr in DriveInfo.GetDrives())
        {
            if (dr.DriveType != DriveType.Fixed) continue;
            var h = CreateFileW($@"\\.\{dr.Name[0]}:", 0, FILE_SHARE_RW, 0, OPEN_EXISTING, 0, 0);
            if (h == -1 || h == 0) continue;
            try
            {
                int* num = stackalloc int[3];
                if (DeviceIoControl(h, IOCTL_STORAGE_GET_DEVICE_NUMBER, null, 0, num, 12, out _, 0))
                {
                    if (!map.TryGetValue(num[1], out var l)) map[num[1]] = l = new();
                    l.Add(dr.Name[0] + ":");
                }
            }
            finally { CloseHandle(h); }
        }
        return map;
    }

    // ---- SMART ---------------------------------------------------------------------------
    static byte[]? SmartCommand(nint h, int driveNo, byte feature)
    {
        const int inSize = 35, outSize = 16 + 512 + 8;
        byte* inb = stackalloc byte[40];
        for (int i = 0; i < 40; i++) inb[i] = 0;
        *(uint*)inb = 512;                    // cBufferSize
        inb[4] = feature;                      // bFeaturesReg: D0 = read data, D1 = read thresholds
        inb[5] = 1; inb[6] = 1;                // sector count, sector number
        inb[7] = 0x4F; inb[8] = 0xC2;          // SMART signature
        inb[9] = (byte)(0xA0 | ((driveNo & 1) << 4));
        inb[10] = 0xB0;                        // SMART command
        inb[12] = (byte)driveNo;
        byte* outb = stackalloc byte[outSize];
        for (int i = 0; i < outSize; i++) outb[i] = 0;
        if (!DeviceIoControl(h, SMART_RCV_DRIVE_DATA, inb, inSize, outb, outSize, out uint ret, 0) || ret < 16 + 512)
            return SmartViaPassThrough(h, feature);
        var data = new byte[512];
        Marshal.Copy((nint)(outb + 16), data, 0, 512);
        return data;
    }

    /// <summary>Same SMART read through IOCTL_ATA_PASS_THROUGH, for controllers that reject the legacy SMART ioctl.</summary>
    static byte[]? SmartViaPassThrough(nint h, byte feature)
    {
        const int hdr = 48, total = hdr + 512;
        byte* b = stackalloc byte[total];
        for (int i = 0; i < total; i++) b[i] = 0;
        *(ushort*)b = hdr;                  // Length
        *(ushort*)(b + 2) = 0x02;           // ATA_FLAGS_DATA_IN
        *(uint*)(b + 8) = 512;              // DataTransferLength
        *(uint*)(b + 12) = 10;              // TimeOutValue (s)
        *(ulong*)(b + 24) = hdr;            // DataBufferOffset
        byte* tf = b + 40;                  // CurrentTaskFile
        tf[0] = feature; tf[1] = 1; tf[2] = 1; tf[3] = 0x4F; tf[4] = 0xC2; tf[5] = 0xA0; tf[6] = 0xB0;
        if (!DeviceIoControl(h, IOCTL_ATA_PASS_THROUGH, b, total, b, total, out uint ret, 0) || ret < total) return null;
        var data = new byte[512];
        Marshal.Copy((nint)(b + hdr), data, 0, 512);
        return data;
    }

    static void ReadSmart(nint h, DriveReport d)
    {
        var data = SmartCommand(h, d.Number, 0xD0);
        if (data == null) { d.Error = "SMART data is not available through this controller"; return; }
        var thr = SmartCommand(h, d.Number, 0xD1);
        d.Attrs = ParseAttributes(data, thr);
        Summarize(d);
    }
}
