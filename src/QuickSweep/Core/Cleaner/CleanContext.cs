namespace QuickSweep.Core.Cleaner;

public sealed class CleanContext
{
    public AppSettings Settings { get; }
    public PathGuard Guard { get; }
    // all from Windows' own records, never from environment variables (an unprivileged program can change those)
    public string Local = TrustedPaths.Local;
    public string Roaming = TrustedPaths.Roaming;
    public string Profile = TrustedPaths.Profile;
    public string ProgramData = TrustedPaths.ProgramData;
    public string Windows = TrustedPaths.Windows;
    public string Temp = TrustedPaths.Temp;
    public string SystemDrive;
    public CleanContext(AppSettings s, PathGuard? guard = null)
    {
        Settings = s; Guard = guard ?? new PathGuard(s);
        SystemDrive = TrustedPaths.SystemDrive;
    }
}
