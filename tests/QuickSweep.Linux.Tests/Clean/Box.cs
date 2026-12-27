using System.Diagnostics;
using System.Runtime.CompilerServices;
using QuickSweep.Core;
using QuickSweep.Core.Cleaner;
using QuickSweep.Native;
using Xunit;

namespace QuickSweep.Linux.Tests.Clean;

internal static class TestPlace
{
    /// <summary>Everything the tests create lives below this folder. It must be a real Linux file system (not /mnt/...).</summary>
    public static readonly string Base = Environment.GetEnvironmentVariable("QUICKSWEEP_TEST_TMP")
        ?? Path.Combine(Environment.GetEnvironmentVariable("HOME") ?? "/nonexistent", "qs-test");

#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void Init()
    {
        if (!OperatingSystem.IsLinux()) return;
        // before anything reads Paths: the tests' own log and settings go to a scratch folder
        var state = Path.Combine(Base, "state-" + Environment.ProcessId);
        Environment.SetEnvironmentVariable("QUICKSWEEP_DATA", state);
        // the test host is killed rather than closed, so the folders of finished runs are removed by the next one
        foreach (var old in Directory.Exists(Base) ? Directory.GetDirectories(Base, "state-*") : Array.Empty<string>())
            if (!Directory.Exists("/proc/" + old[(old.LastIndexOf('-') + 1)..])) try { Directory.Delete(old, true); } catch { }
    }
#pragma warning restore CA2255

    public static int Run(string program, params string[] args)
    {
        var psi = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode;
    }

    static bool? _sudo;
    public static bool Sudo => _sudo ??= OperatingSystem.IsLinux() && Run("sudo", "-n", "true") == 0;
}

public sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute() { if (!OperatingSystem.IsLinux()) Skip = "Linux only"; }
}

public sealed class LinuxTheoryAttribute : TheoryAttribute
{
    public LinuxTheoryAttribute() { if (!OperatingSystem.IsLinux()) Skip = "Linux only"; }
}

/// <summary>Needs passwordless sudo (the WSL test system has it): mounts, other owners, immutable files.</summary>
public sealed class SudoFactAttribute : FactAttribute
{
    public SudoFactAttribute() { if (!TestPlace.Sudo) Skip = "needs Linux with passwordless sudo"; }
}

/// <summary>
/// A make-believe computer in a sandbox: its own home, /tmp, /var/tmp and system folders, and a folder "outside" holding
/// things that must survive. The cleaner only ever sees these.
/// </summary>
internal sealed class Box : IDisposable
{
    public string Root { get; }
    public string Home { get; }
    public string Tmp => Root + "/tmp";
    public string System => Root + "/system";
    public string Outside => Root + "/outside";
    public AppSettings Settings { get; } = new() { CleanerDryRun = false };
    public List<RunningProgram> Programs { get; } = new() { new(1, 0, new[] { "init" }, "init") };
    public double DaysLater { get; set; }
    readonly List<string> _mounts = new(), _immutable = new();
    LinuxEnv? _env;

    public Box()
    {
        Root = TestPlace.Base + "/qs-box-" + Guid.NewGuid().ToString("N")[..10];
        Home = Root + "/home";
        foreach (var d in new[] { Home, Tmp, Root + "/vartmp", System, Outside }) Directory.CreateDirectory(d);
        Root = LinuxFs.RealPath(Root)!;
        Home = Root + "/home";
    }

    public LinuxEnv Env => _env ??= MakeEnv(Home);

    public LinuxEnv MakeEnv(string homeVariable, Func<string, string?>? more = null)
    {
        var env = LinuxEnv.From(n => n == "HOME" ? homeVariable : more?.Invoke(n), () => null, LinuxFs.geteuid());
        env.TmpRoots = new[] { (Tmp, 7), (Root + "/vartmp", 30) };
        env.SystemRoot = System;
        env.Programs = () => Programs.ToList();
        env.Now = () => DateTime.UtcNow.AddDays(DaysLater);
        return env;
    }

    public CleanContext Context() => new(Settings, Env);
    public PathGuard Guard() => new(Env, Settings.ProtectedFolders);

    /// <summary>"~/x" is in the box's home, "a/b" in the box.</summary>
    public string P(string path) => path == "~" ? Home : path.StartsWith("~/") ? Home + path[1..] : path.StartsWith('/') ? path : Root + "/" + path;

    public string Dir(string path) { var p = P(path); Directory.CreateDirectory(p); return p; }

    public string File(string path, string content = "x")
    {
        var p = P(path);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        global::System.IO.File.WriteAllText(p, content);
        return p;
    }

    /// <summary>
    /// Runs a stand-in for a program: a copy of bash under that name, which waits until it is killed. Not a copy of sleep: where the coreutils are
    /// one program that goes by its name (Ubuntu 26.04), a renamed copy quits at once. Copied by cp, not File.Copy: a test that starts a process
    /// on another thread would inherit the open file, and starting it then fails with "Text file busy".
    /// </summary>
    public global::System.Diagnostics.Process Run(string path)
    {
        var exe = File(path, "");
        using (var copy = global::System.Diagnostics.Process.Start("cp", new[] { "/usr/bin/bash", exe })) copy.WaitForExit();
        global::System.IO.File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.UserWrite);
        var start = new global::System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardInput = true };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("read -t 60");
        return global::System.Diagnostics.Process.Start(start)!;
    }

    public string Link(string path, string target)
    {
        var p = P(path);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        global::System.IO.File.CreateSymbolicLink(p, P(target));
        return p;
    }

    public static bool Exists(string path) => LinuxFs.LStat(path, out _) == 0;

    /// <summary>A file that must survive, with content to compare.</summary>
    public string Precious(string path = "outside/precious/thesis.txt") => File(path, "do not lose me");
    public static void AssertIntact(string path) => Assert.Equal("do not lose me", global::System.IO.File.ReadAllText(path));

    public List<CategoryResult> Scan() => CleanerEngine.ScanAll(Context(), null, default);
    public List<CleanItem> Items(string category) => Scan().Single(r => r.Category.Id == category).Items;
    public CleanItem Item(string category, string path) => Assert.Single(Items(category), i => i.Path == P(path));
    public bool Offered(string category, string path) => Items(category).Any(i => i.Path == P(path) && i.Selectable);
    public bool Listed(string category, string path) => Items(category).Any(i => i.Path == P(path));

    /// <summary>An item as a scan would hand it over, made by hand (for attacks between scan and delete).</summary>
    public CleanItem Hand(string category, string path, DeleteMode mode = DeleteMode.Permanent)
        => new() { Category = category, Path = P(path), Display = path, Mode = mode, IsDirectory = Directory.Exists(P(path)) };

    public Deleter Deleter(Action<string, IReadOnlyList<string>>? afterList = null, Action<string>? beforeOpen = null, bool dry = false)
        => new(Context()) { DryRun = dry, AfterEnumerate = afterList, BeforeOpen = beforeOpen };

    public DeleteResult Delete(CleanItem item, bool force = false, Action<string, IReadOnlyList<string>>? afterList = null, Action<string>? beforeOpen = null)
        => Deleter(afterList, beforeOpen).Run(new[] { item }, force, null, default)[0];

    /// <summary>Sets both times of a file or folder (days from now, negative is the past).</summary>
    public static void Touch(string path, int days)
    {
        var when = DateTime.UtcNow.AddDays(days);
        if (Directory.Exists(path)) { Directory.SetLastAccessTimeUtc(path, when); Directory.SetLastWriteTimeUtc(path, when); }
        else { global::System.IO.File.SetLastAccessTimeUtc(path, when); global::System.IO.File.SetLastWriteTimeUtc(path, when); }
    }

    public void Pipe(string path) => Assert.Equal(0, TestPlace.Run("mkfifo", P(path)));

    public void BindMount(string source, string target)
    {
        Assert.Equal(0, TestPlace.Run("sudo", "-n", "mount", "--bind", P(source), P(target)));
        _mounts.Add(P(target));
    }

    public void MountTmpfs(string target)
    {
        Assert.Equal(0, TestPlace.Run("sudo", "-n", "mount", "-t", "tmpfs", "-o", $"size=16m,uid={LinuxFs.geteuid()},mode=700", "tmpfs", P(target)));
        _mounts.Add(P(target));
    }

    public void MakeImmutable(string path)
    {
        Assert.Equal(0, TestPlace.Run("sudo", "-n", "chattr", "+i", P(path)));
        _immutable.Add(P(path));
    }

    public void Dispose()
    {
        foreach (var m in Enumerable.Reverse(_mounts)) TestPlace.Run("sudo", "-n", "umount", m);
        foreach (var f in _immutable) TestPlace.Run("sudo", "-n", "chattr", "-i", f);
        // the sandbox only, never across a mount; rm removes links without following them
        if (!Root.Contains("/qs-box-")) return;
        TestPlace.Run("chmod", "-R", "u+rwX", Root);
        if (TestPlace.Run("rm", "-rf", "--one-file-system", Root) != 0 && TestPlace.Sudo)
            TestPlace.Run("sudo", "-n", "rm", "-rf", "--one-file-system", Root);
    }
}
