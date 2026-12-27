namespace QuickSweep.Core;

public sealed class GameInfo
{
    public string Name = "";
    public string ExeName = "";
    public string? Path;
    public int Pid;
    public long CreateTime;
    public DateTime Started = DateTime.Now;
    public bool ByFullscreen;
}
