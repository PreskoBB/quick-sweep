using QuickSweep.Native;

namespace QuickSweep.Core;

public sealed class AppGroup
{
    public string Key = "";
    public string Name = "";
    public string? ExePath;
    public long PrivateBytes, Commit;
    public int Count;
    public bool Protected;
    public List<ProcInfo> Procs = new();
}
