using System.Diagnostics;
using Xunit;

namespace QuickSweep.Tests;

/// <summary>Sandbox folder for tests that touch the disk. Set QUICKSWEEP_TEST_TMP to keep it off the system drive.</summary>
public sealed class Sandbox : IDisposable
{
    public string Root { get; }
    public Sandbox()
    {
        var baseDir = Environment.GetEnvironmentVariable("QUICKSWEEP_TEST_TMP") ?? Path.GetTempPath();
        Root = Path.Combine(baseDir, "quicksweep-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Root);
    }
    public string Dir(params string[] parts) { var p = Path.Combine(new[] { Root }.Concat(parts).ToArray()); Directory.CreateDirectory(p); return p; }
    public string File(string rel, string content = "x")
    {
        var p = Path.Combine(Root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); System.IO.File.WriteAllText(p, content); return p;
    }
    /// <summary>NTFS junction (no admin needed).</summary>
    public string Junction(string linkRel, string target)
    {
        var link = Path.Combine(Root, linkRel);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(psi)!; p.WaitForExit();
        Assert.True(p.ExitCode == 0, "mklink failed");
        return link;
    }
    public void Dispose()
    {
        try
        {
            // remove junctions first so cleanup can never reach a target
            foreach (var d in Directory.EnumerateDirectories(Root, "*", SearchOption.AllDirectories).ToList())
                try { if (System.IO.File.GetAttributes(d).HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(d, false); } catch { }
            Directory.Delete(Root, true);
        }
        catch { }
    }
}
