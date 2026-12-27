using QuickSweep.Core;
using QuickSweep.Core.Cleaner;
using QuickSweep.Native;
using Xunit;

namespace QuickSweep.Linux.Tests.Clean;

public class PathsTests
{
    static Paths.Resolution Resolve(string? passwd, params (string name, string value)[] env)
        => Paths.ResolveFor(n => env.FirstOrDefault(e => e.name == n).value, () => passwd);

    [LinuxFact]
    public void TheXdgFoldersOrTheirDefaults()
    {
        var d = Resolve(null, ("HOME", "/home/u"));
        Assert.Equal("/home/u/.local/state/quicksweep", d.Data);
        Assert.Equal("/home/u/.local/state/quicksweep/run", d.Runtime);
        var x = Resolve(null, ("HOME", "/home/u"), ("XDG_STATE_HOME", "/s"), ("XDG_RUNTIME_DIR", "/run/user/7/"));
        Assert.Equal("/s/quicksweep", x.Data);
        Assert.Equal("/run/user/7/quicksweep", x.Runtime);
    }

    [LinuxFact]
    public void RelativeValuesAreIgnoredAndHomeComesFromTheAccount()
    {
        var r = Resolve("/home/acc", ("XDG_STATE_HOME", "state"), ("XDG_RUNTIME_DIR", "run"), ("HOME", "not/full"));
        Assert.Equal("/home/acc/.local/state/quicksweep", r.Data);
        Assert.Equal("/home/acc/.local/state/quicksweep/run", r.Runtime);
        Assert.NotNull(Resolve(null).Refused);
        Assert.NotEmpty(LinuxFs.PasswdHome(LinuxFs.geteuid())!);
    }

    [LinuxFact]
    public void TheOverrideMovesBoth()
    {
        var r = Resolve(null, ("HOME", "/home/u"), ("QUICKSWEEP_DATA", "/scratch/x"), ("XDG_RUNTIME_DIR", "/run/user/7"));
        Assert.Equal(("/scratch/x", "/scratch/x", true), (r.Data, r.Runtime, r.Custom));
        // a relative override must not fall back to the real folders
        Assert.NotNull(Resolve(null, ("HOME", "/home/u"), ("QUICKSWEEP_DATA", "x")).Refused);
        Assert.True(Paths.IsCustom);
        Assert.Equal(Paths.Data, Paths.Runtime);
    }

    [LinuxFact]
    public void FoldersArePrivate()
    {
        using var box = new Box();
        var dir = box.P("outside/state");
        Assert.Null(Paths.Prepare(dir));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(dir));
        TestPlace.Run("chmod", "755", dir);
        Assert.Null(Paths.Prepare(dir));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(dir));
        box.Link("outside/linked-state", "outside/state");
        Assert.NotNull(Paths.Prepare(box.P("outside/linked-state")));
        Assert.NotNull(Paths.Prepare("/tmp"));   // another user's
        Assert.True(Paths.Writable, Paths.Refused);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Paths.Public));
    }

    [LinuxFact]
    public void RootIsRefusedWithOneSentence()
    {
        Assert.Null(Paths.RootRefusal(1000, 1000));
        Assert.Equal(Paths.RootSentence, Paths.RootRefusal(0, 0));
        Assert.Equal(Paths.RootSentence, Paths.RootRefusal(1000, 0));
        Assert.Null(Paths.RootRefusal());   // the tests run as a normal user
        Assert.DoesNotContain('\n', Paths.RootSentence);
    }
}

public class SafeIoTests
{
    [LinuxFact]
    public void WritesPrivatelyAndReplacesAsAWhole()
    {
        using var box = new Box();
        var f = box.P("outside/s.json");
        Assert.True(SafeIo.TryWriteText(f, "one", false, out var why), why);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(f));
        LinuxFs.LStat(f, out var first);
        Assert.True(SafeIo.TryWriteText(f, "two", false, out why), why);
        LinuxFs.LStat(f, out var second);
        Assert.NotEqual(first.Ino, second.Ino);                     // a new file renamed over the old one
        Assert.True(SafeIo.TryWriteText(f, " three", true, out why), why);
        Assert.Equal(ReadResult.Ok, SafeIo.TryReadSmall(f, 100, out var text, out _));
        Assert.Equal("two three", text);
        Assert.Equal(9, SafeIo.LengthOrZero(f));
        Assert.Single(Directory.EnumerateFileSystemEntries(box.Outside));   // no temporary file left
    }

    [LinuxFact]
    public void NeverFollowsALink()
    {
        using var box = new Box();
        var victim = box.Precious("outside/victim");
        var link = box.Link("outside/state/s.json", "outside/victim");
        Assert.Equal(ReadResult.Rejected, SafeIo.TryReadSmall(link, 100, out _, out var why));
        Assert.Contains("link", why);
        Assert.False(SafeIo.TryWriteText(link, "evil", false, out _));
        Assert.False(SafeIo.TryWriteText(link, "evil", true, out _));
        Box.AssertIntact(victim);

        var folderLink = box.Link("outside/linkdir", "outside/state");
        Assert.False(SafeIo.TryWriteText(folderLink + "/new", "x", false, out _));
        Assert.Equal(ReadResult.Rejected, SafeIo.TryReadSmall(folderLink + "/new", 100, out _, out _));

        Assert.True(SafeIo.TryDelete(link, out why), why);
        Assert.False(Box.Exists(link));
        Box.AssertIntact(victim);
    }

    [LinuxFact]
    public void CapsTheSizeAndSaysWhatIsMissing()
    {
        using var box = new Box();
        var big = box.File("outside/big", new string('x', 5000));
        Assert.Equal(ReadResult.Rejected, SafeIo.TryReadSmall(big, 4999, out _, out var why));
        Assert.Contains("larger", why);
        Assert.Equal(ReadResult.Ok, SafeIo.TryReadSmall(big, 5000, out var text, out _));
        Assert.Equal(5000, text.Length);
        Assert.Equal(ReadResult.Missing, SafeIo.TryReadSmall(box.P("outside/none"), 10, out _, out _));
        Assert.Equal(ReadResult.Missing, SafeIo.TryReadSmall(box.P("outside/no/folder"), 10, out _, out _));
        Assert.True(SafeIo.TryDelete(box.P("outside/none"), out _));
        Assert.Equal(ReadResult.Rejected, SafeIo.TryReadSmall("/proc/self/fd", 10, out _, out _));
    }

    [LinuxFact]
    public void APipeInPlaceOfAStateFileDoesNotHang()
    {
        using var box = new Box();
        box.Pipe("outside/s");
        var task = Task.Run(() => (SafeIo.TryReadSmall(box.P("outside/s"), 10, out _, out _), SafeIo.TryWriteText(box.P("outside/s"), "x", true, out _)));
        Assert.True(task.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal((ReadResult.Rejected, false), task.Result);
    }

    [LinuxFact]
    public void SettingsGoThroughStateIo()
    {
        Assert.True(Paths.Writable, Paths.Refused);
        Assert.StartsWith(TestPlace.Base, Paths.Data);
        var s = AppSettings.Load();
        s.CpuAlertC = 77;
        Assert.True(s.Save());
        Assert.Equal(77, AppSettings.Load().CpuAlertC);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Paths.File("settings.json")));
    }
}

public class NamesTests
{
    [LinuxFact]
    public void AnyBytesGoThereAndBack()
    {
        var random = new Random(7);
        for (int i = 0; i < 5000; i++)
        {
            var bytes = new byte[random.Next(1, 24)];
            random.NextBytes(bytes);
            Assert.Equal(bytes, FsName.ToBytes(FsName.FromBytes(bytes)));
        }
        Assert.Equal("a\uD83D\uDE00", FsName.FromBytes("a\uD83D\uDE00"u8));
        Assert.Equal(@"a\nb", FsName.Show("a\nb"));
        Assert.Equal("x\uFFFD", FsName.Show("x\uDCFF"));
    }

    [LinuxFact]
    public void MountListWithSpaces()
        => Assert.Contains("/media/u/My Disk", LinuxEnv.ParseMountInfo("36 35 98:0 / /media/u/My\\040Disk rw - ext4 /dev/sda1 rw\n"));
}

public class DiskScannerTests
{
    static DirNode Scan(string root) => DiskScanner.Scan(root, new ScanProgress(), default);

    [LinuxFact]
    public void SizesAreWhatTheDriveHoldsAndHardLinksCountOnce()
    {
        using var box = new Box();
        var f = box.File("outside/a/file", new string('x', 1 << 20));
        box.Dir("outside/b");
        Assert.Equal(0, TestPlace.Run("ln", f, box.P("outside/b/again")));
        box.Link("outside/link", "outside/a");
        Assert.Equal(0, TestPlace.Run("truncate", "-s", "100M", box.P("outside/sparse")));

        var root = Scan(box.Outside + "/");
        Assert.Equal(box.Outside, root.FullPath);
        Assert.InRange(root.Size, 1 << 20, (1 << 20) + 16_384);
        Assert.Equal(2, root.Dirs);
        Assert.DoesNotContain(root.Children, c => c.Name == "link");
    }

    [LinuxFact]
    public void ALinkedFolderGivenAsTheRootIsScannedWhereItIs()
    {
        using var box = new Box();
        box.File("outside/real/f", "x");
        box.Link("outside/alias", "outside/real");
        var root = Scan(box.P("outside/alias"));
        Assert.Equal(box.P("outside/real"), root.FullPath);
        Assert.Equal(1, root.Files);
    }

    [LinuxFact]
    public void NamesThatAreNotTextAreStillWalked()
    {
        using var box = new Box();
        int dir = LinuxFs.Open(box.Outside, LinuxFs.O_RDONLY | LinuxFs.O_DIRECTORY);
        byte[] bad = { (byte)'d', 0xFF };
        LinuxFs.MkdirAt(dir, bad, 0x1C0);
        int sub = LinuxFs.OpenAt(dir, bad, LinuxFs.O_RDONLY | LinuxFs.O_DIRECTORY);
        LinuxFs.Close(LinuxFs.OpenAt(sub, "f"u8.ToArray(), LinuxFs.O_WRONLY | LinuxFs.O_CREAT, 0x180));
        LinuxFs.Close(sub);
        LinuxFs.Close(dir);
        Assert.Equal(1, Scan(box.Outside).Files);
    }

    [LinuxFact]
    public void ProcAndSysAreNeverEntered()
    {
        Assert.Equal(0, Scan("/proc").Files);
        Assert.Equal(0, Scan("/sys/").Size);
    }

    [SudoFact, Trait("Needs", "Sudo")]
    public void AnotherDriveMountedInsideIsLeftOut()
    {
        using var box = new Box();
        box.File("outside/scan/own", "x");
        box.Dir("outside/scan/drive");
        box.MountTmpfs("outside/scan/drive");
        box.File("outside/scan/drive/big", new string('y', 100_000));
        box.Dir("outside/scan/bound");
        box.File("outside/elsewhere/other", new string('z', 100_000));
        box.BindMount("outside/elsewhere", "outside/scan/bound");

        var root = Scan(box.P("outside/scan"));
        Assert.Equal(1, root.Files);
        Assert.True(root.Size < 50_000);
    }
}
