using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using QuickSweep.Core;
using SkiaSharp;

namespace QuickSweep.Ui;

/// <summary>The little things of this interface that are not settings of the shared program.</summary>
public sealed class UiState
{
    public bool KeepRunning { get; set; }
    public static UiState Load() => JsonStore.Load<UiState>("ui.json");
    public void Save() => JsonStore.Save("ui.json", this);
}

internal static class Desktop
{
    /// <summary>Shows a folder in the user's file manager, on a click only.</summary>
    public static void Open(string folder)
    {
        if (!Path.IsPathFullyQualified(folder)) return;
        try
        {
            var start = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            start.ArgumentList.Add(folder);
            Process.Start(start)?.Dispose();
        }
        catch (Exception e) { Log.Write("xdg-open: " + e.Message); }
    }
}

internal static class Memory
{
    [DllImport("libc")] static extern int malloc_trim(nuint pad);

    /// <summary>After a window closed: collect what it used and hand it back to the system.</summary>
    public static void Release() => Dispatcher.UIThread.Post(() =>
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        try
        {
            SKGraphics.PurgeAllCaches();
            if (OperatingSystem.IsLinux()) malloc_trim(0);
        }
        catch (Exception e) { Log.Write("memory release: " + e.Message); }     // not glibc
    }, DispatcherPriority.Background);
}
