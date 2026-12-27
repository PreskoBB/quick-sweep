using Avalonia;
using Avalonia.Controls;
using QuickSweep.Core;
using QuickSweep.Ui;

namespace QuickSweep;

internal sealed record StartOptions(
    bool Version = false, bool Background = false, bool Demo = false,
    string? Page = null, string? Shots = null, string? Dump = null, string? Data = null, bool Open = false,
    bool DemoProblem = false, bool DemoWorse = false, bool? Login = null)
{
    public static StartOptions Parse(IEnumerable<string> args)
    {
        var o = new StartOptions();
        foreach (var a in args)
        {
            string? Value(string name) => a.StartsWith(name + "=", StringComparison.Ordinal) ? a[(name.Length + 1)..] : null;
            if (a == "--version") o = o with { Version = true };
            else if (a == "--background") o = o with { Background = true };
            else if (a == "--demo") o = o with { Demo = true };
            // sample data with something wrong with the drives, to see the warnings
            else if (a is "--demo-problem" or "--demo-problem=worse") o = o with { Demo = true, DemoProblem = true, DemoWorse = a.EndsWith("worse") };
            else if (a == "--open") o = o with { Open = true };
            else if (a is "--autostart=on" or "--autostart=off") o = o with { Login = a.EndsWith("on") };
            else if (Value("--open") is { } page) o = o with { Open = true, Page = page };
            else if (Value("--shots") is { Length: > 0 } shots) o = o with { Shots = shots };
            else if (Value("--dump") is { Length: > 0 } dump) o = o with { Dump = dump };
            else if (Value("--data") is { Length: > 0 } data) o = o with { Data = data };
        }
        return o;
    }
}

internal static class Program
{
    public static int Main(string[] args)
    {
        // before anything touches a file: root would leave root-owned files in the user's folders
        if (Paths.RootRefusal() is { } refusal) { Console.Error.WriteLine(refusal); return 1; }
        var o = StartOptions.Parse(args);
        if (o.Version)
        {
            Console.WriteLine($"Quick Sweep {typeof(Program).Assembly.GetName().Version?.ToString(3)}");
            return 0;
        }
        if (o.Data != null) Environment.SetEnvironmentVariable("QUICKSWEEP_DATA", Path.GetFullPath(o.Data));
        // for install.sh: the file is written by the same code as the switch in Settings
        if (o.Login is { } login)
        {
            if (Autostart.Set(login) is not { } why) return 0;
            Console.Error.WriteLine(why);
            return 1;
        }

        if (o.Shots != null) return Ui.Shots.Run(o);
        if (o.Dump != null) return Ui.Dump.Run(o.Dump);

        // an unknown page name opens the main window, as on Windows
        var page = o.Page == null ? null : OpenRequest.Parse(o.Page) is { Length: > 0 } key ? key : null;
        if (!SingleInstance.TryAcquire())
        {
            if (o.Background) return 0;       // started at login while it runs already
            if (SingleInstance.Send(page ?? "")) return 0;
            Console.Error.WriteLine("Quick Sweep is running but does not answer.");
            return 1;
        }
        App.Options = o with { Page = page };
        try { return BuildApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown); }
        catch (Exception e)
        {
            Log.Write("could not start: " + e);
            Console.Error.WriteLine("Quick Sweep could not start: " + e.Message + " (it needs a graphical session: X11 or XWayland).");
            SingleInstance.Release();
            return 1;
        }
    }

    internal static AppBuilder BuildApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        // software rendering: a monitor must not wake the GPU it measures, and it keeps the GPU driver out of memory
        .With(new X11PlatformOptions { WmClass = "quicksweep", RenderingMode = new[] { X11RenderingMode.Software } })
        .With(Fonts())
        .WithInterFont();

    // the built-in font is the default: a minimal system may have no font installed at all, and Avalonia then refuses to start
    internal static Avalonia.Media.FontManagerOptions Fonts() => new() { DefaultFamilyName = "fonts:Inter#Inter" };
}
