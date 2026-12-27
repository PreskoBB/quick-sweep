using System.Diagnostics;
using QuickSweep.Linux.Tests.Clean;
using Xunit;

namespace QuickSweep.Tests.Ui;

/// <summary>What a system that has next to nothing installed must not need.</summary>
public class BareSystemTests
{
    [Fact]
    public void Nothing_needs_the_system_openssl()
    {
        // the bundled runtime loads the system's libssl on the first use and aborts where only OpenSSL 4 is installed
        var used = typeof(Program).Assembly.GetReferencedAssemblies().Where(a => a.Name!.Contains("Cryptography")).Select(a => a.Name);
        Assert.True(!used.Any(), "quicksweep uses " + string.Join(", ", used) + ": hash or sign without it (see StartupManager.Sum)");
    }

    [LinuxFact]
    public void It_draws_on_a_system_without_any_font()
    {
        var dir = Directory.CreateTempSubdirectory("qs-nofont-").FullName;
        try
        {
            var config = Path.Combine(dir, "fonts.conf");
            File.WriteAllText(config, $"<?xml version=\"1.0\"?><fontconfig><cachedir>{dir}/cache</cachedir></fontconfig>");
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
                { UseShellExecute = false, RedirectStandardError = true };
            foreach (var a in new[] { Path.Combine(AppContext.BaseDirectory, "quicksweep.dll"), "--shots=" + dir + "/shots", "--demo" })
                start.ArgumentList.Add(a);
            start.Environment["FONTCONFIG_FILE"] = config;
            start.Environment["QUICKSWEEP_DATA"] = dir + "/data";
            using var p = Process.Start(start)!;
            var errors = p.StandardError.ReadToEndAsync();
            Assert.True(p.WaitForExit(90_000), "it did not finish");
            Assert.True(p.ExitCode == 0, errors.Result);
            Assert.True(File.Exists(dir + "/shots/flyout.png"));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
