using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using QuickSweep.Core;

namespace QuickSweep.Ui;

/// <summary><c>--shots=&lt;dir&gt; [--demo]</c>: every page and the flyout as PNG, rendered by Skia without any display server.</summary>
internal static class Shots
{
    public static int Run(StartOptions o)
    {
        string dir = Path.GetFullPath(o.Shots!);
        string? temp = null;
        try
        {
            Directory.CreateDirectory(dir);
            if (o.Demo)
            {
                Demo.On = true;     // sample data, and a throw-away state folder
                Demo.Problem = o.DemoProblem; Demo.Worse = o.DemoWorse;
                if (Environment.GetEnvironmentVariable("QUICKSWEEP_DATA") is not { Length: > 0 })
                    Environment.SetEnvironmentVariable("QUICKSWEEP_DATA", temp = Directory.CreateTempSubdirectory("quicksweep-demo-").FullName);
            }
            BuildHeadless().SetupWithoutStarting();
            Render(dir);
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("Could not render: " + e);
            return 1;
        }
        finally
        {
            if (temp != null) try { Directory.Delete(temp, true); } catch { }
        }
    }

    internal static AppBuilder BuildHeadless() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .With(Program.Fonts())
        .WithInterFont();

    static void Render(string dir)
    {
        var monitor = new SystemMonitor(AppSettings.Load());
        App.Mon = monitor;
        App.StartModules(monitor);
        if (Demo.On) { Demo.SeedSessions(); monitor.StartDemo(); }
        else monitor.Start();
        Pump(Demo.On ? 200 : 7000);       // real sensors and the process scan need a moment
        monitor.RefreshGroups();
        Pump(Demo.On ? 100 : 1500);

        TrayPreview(Path.Combine(dir, "tray-icon.png"));

        var flyout = new FlyoutWindow(monitor, _ => { });
        flyout.Begin();
        flyout.Show();
        flyout.RefreshApps();
        Pump(1200);
        Save(flyout, Path.Combine(dir, "flyout.png"));
        flyout.Close();

        var main = new MainWindow(monitor);
        main.Show();
        foreach (var key in main.Keys.ToList())
        {
            main.Navigate(key);
            Pump(1200);
            if (main.Current is DiskPage disk) { DiskPictures(main, disk, dir); continue; }
            if (main.Current is SettingsPage settings)
            {
                // a long page: one picture of the top part, one of the end
                main.Height = 1500; Pump(300);
                Save(main, Path.Combine(dir, "settings.png"));
                settings.ScrollToEnd(); Pump(300);
                Save(main, Path.Combine(dir, "settings-lists.png"));
                main.Height = 720;
                continue;
            }
            if (Demo.On && main.Current is NetworkPage network) { network.DemoHover(); Pump(300); }
            Save(main, Path.Combine(dir, $"{key}.png"));
        }
        main.Close();
        App.StopModules();
        monitor.Dispose();
    }

    static void DiskPictures(MainWindow main, DiskPage disk, string dir)
    {
        Wait(disk.DemoCleanAsync);
        Pump(500);
        main.Height = 1500; Pump(300);
        Save(main, Path.Combine(dir, "disk.png"));
        if (disk.SampleConfirm() is { } confirm)
        {
            confirm.Show();
            Pump(300);
            Save(confirm, Path.Combine(dir, "disk-confirm.png"));
            confirm.Close();
        }
        Wait(disk.DemoExploreAsync);
        Pump(500);
        main.Height = 900; Pump(300);
        Save(main, Path.Combine(dir, "disk-explore.png"));
        main.Height = 720;
    }

    /// <summary>Runs the dispatcher for a while, so that timers, posted work and layout happen.</summary>
    internal static void Pump(int ms)
    {
        var sw = Stopwatch.StartNew();
        do { Dispatcher.UIThread.RunJobs(); Thread.Sleep(15); }
        while (sw.ElapsedMilliseconds < ms);
        Dispatcher.UIThread.RunJobs();
    }

    static void Wait(Func<Task> work)
    {
        var task = Dispatcher.UIThread.InvokeAsync(work);
        while (!task.IsCompleted) Pump(30);
        task.GetAwaiter().GetResult();
    }

    internal static void Save(TopLevel window, string path)
    {
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("nothing was rendered");
        frame.Save(path, new PngBitmapEncoderOptions());
    }

    /// <summary>The icon as a panel shows it, at 22, 24, 32 and 48 px on a dark and on a light panel, magnified.</summary>
    internal static void TrayPreview(string path)
    {
        var pairs = new (double? c, double? g)[] { (48, 41), (68, 63), (78, 71), (88, 79), (93, 85), (null, 41) };
        int[] sizes = { 22, 24, 32, 48 };
        const int Zoom = 4, Pad = 12;
        int cell = 48 * Zoom + Pad, width = pairs.Length * cell + Pad, height = sizes.Length * cell * 2 + Pad;
        using var sheet = new RenderTargetBitmap(new PixelSize(width, height));
        using (var dc = sheet.CreateDrawingContext())
        {
            string[] panels = { "#1B1B1F", "#E9E9EC" };
            for (int p = 0; p < 2; p++)
                for (int r = 0; r < sizes.Length; r++)
                {
                    int y = p * sizes.Length * cell + r * cell;
                    dc.DrawRectangle(Palette.Frozen(panels[p]), null, new Rect(0, y, width, cell + Pad));
                    for (int c = 0; c < pairs.Length; c++)
                    {
                        using var icon = TrayIconRenderer.Bitmap(pairs[c].c, pairs[c].g);
                        // first scaled to the panel's size (that is what the panel does), then magnified without smoothing
                        using var small = new RenderTargetBitmap(new PixelSize(sizes[r], sizes[r]));
                        using (var s = small.CreateDrawingContext())
                        using (s.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                            s.DrawImage(icon, new Rect(0, 0, sizes[r], sizes[r]));
                        using (dc.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
                            dc.DrawImage(small, new Rect(Pad + c * cell, y + Pad, sizes[r] * Zoom, sizes[r] * Zoom));
                    }
                }
        }
        sheet.Save(path, new PngBitmapEncoderOptions());
    }
}
