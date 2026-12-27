namespace QuickSweep.Native;

public readonly record struct ProcInfo(
    int Pid, int ParentPid, string Name, long PrivateWs, long WorkingSet, long Commit,
    long CpuTime, long CreateTime, int Threads, int Session);

public readonly record struct MemoryLists(long Zero, long Free, long Modified, long Standby);
