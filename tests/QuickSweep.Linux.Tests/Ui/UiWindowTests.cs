using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using QuickSweep.Core;
using QuickSweep.Ui;
using Xunit;

namespace QuickSweep.Tests.Ui;

/// <summary>One thread with a headless Avalonia (set up the way --shots does it) for all window tests.</summary>
public sealed class HeadlessFixture : IDisposable
{
    readonly BlockingCollection<(Action work, TaskCompletionSource done)> _jobs = new();

    public HeadlessFixture()
    {
        var ready = new TaskCompletionSource();
        new Thread(() =>
        {
            try { Shots.BuildHeadless().SetupWithoutStarting(); ready.SetResult(); }
            catch (Exception e) { ready.SetException(e); return; }
            foreach (var (work, done) in _jobs.GetConsumingEnumerable())
                try { work(); done.SetResult(); }
                catch (Exception e) { done.SetException(e); }
        }) { IsBackground = true, Name = "headless ui" }.Start();
        ready.Task.GetAwaiter().GetResult();
    }

    public Task Run(Action test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _jobs.Add((test, done));
        return done.Task;
    }

    public void Dispose() => _jobs.CompleteAdding();
}

// The windows read the machine through Host (app names for the memory list), so they must not run while a system test has Host
// pointed at its fake root: the app list would be cached before that test has written its .desktop files.
[Collection("system")]
public class UiWindowTests : IClassFixture<HeadlessFixture>
{
    readonly HeadlessFixture _ui;
    public UiWindowTests(HeadlessFixture ui) => _ui = ui;

    static SystemMonitor Monitor()
    {
        var monitor = new SystemMonitor(new AppSettings());
        App.Mon = monitor;
        return monitor;
    }

    [Fact]
    public Task Every_page_opens_with_no_readings_at_all() => _ui.Run(() =>
    {
        var main = new MainWindow(Monitor());
        main.Show();
        Assert.Equal(PageKeys.BuiltIn, main.Keys);
        foreach (var key in main.Keys.ToList())
        {
            main.Navigate(key);
            Shots.Pump(50);
            Assert.NotNull(main.Current);
            Assert.False(main.Current is TextBlock, $"the page '{key}' could not be opened: {(main.Current as TextBlock)?.Text}");
        }
        main.Navigate("no-such-page");
        Assert.IsType<SessionsPage>(main.Current);
        main.Close();
    });

    [Fact]
    public Task The_disk_page_still_has_its_panel_after_another_page() => _ui.Run(() =>
    {
        var main = new MainWindow(Monitor());
        main.Show();
        main.Navigate("disk");
        var disk = Assert.IsType<DiskPage>(main.Current);
        main.Navigate("sessions");
        main.Navigate("disk");
        Shots.Pump(50);
        Assert.IsType<CleanerPanel>(disk.FindControl<ContentControl>("Host")!.Content);
        main.Close();
    });

    [Fact]
    public Task A_page_that_fails_does_not_lock_the_window() => _ui.Run(() =>
    {
        MainWindow.Tell(new BrokenPage(), true);
        MainWindow.Tell(new BrokenPage(), false);
    });

    sealed class BrokenPage : UserControl, IPage
    {
        public void OnShown() => throw new InvalidOperationException("shown");
        public void OnHidden() => throw new InvalidOperationException("hidden");
    }

    [Fact]
    public Task A_real_delete_needs_the_typed_word() => _ui.Run(() =>
    {
        var items = new List<Core.Cleaner.CleanItem> { new() { Path = "/x/cache", Bytes = 10, Mode = Core.Cleaner.DeleteMode.Permanent } };
        var real = new CleanConfirmWindow(items, dryRun: false);
        Assert.False(real.Allowed);
        real.FindControl<TextBox>("TypeInput")!.Text = "delete";
        Assert.False(real.Allowed);
        real.FindControl<TextBox>("TypeInput")!.Text = CleanConfirmWindow.Phrase;
        Assert.True(real.Allowed);
        Assert.True(new CleanConfirmWindow(items, dryRun: true).Allowed);
    });

    [Fact]
    public Task A_second_clean_cannot_start_while_one_runs() => _ui.Run(() =>
    {
        var panel = new CleanerPanel(Monitor());
        var item = new Core.Cleaner.CleanItem { Path = "/x/cache", Bytes = 10 };
        var result = new Core.Cleaner.CategoryResult { Category = new() { Id = "x", Title = "X" }, Items = { item } };
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(CleanerPanel).GetField("_cats", hidden)!.SetValue(panel, new List<CategoryVm> { new(result) });
        void Summary() => typeof(CleanerPanel).GetMethod("UpdateSummary", hidden)!.Invoke(panel, null);
        item.Selected = true;
        Summary();
        Assert.True(panel.FindControl<Button>("CleanButton")!.IsEnabled);
        panel.FindControl<Button>("ScanButton")!.IsEnabled = false;        // what a running clean does
        Summary();                                                        // somebody ticks another item meanwhile
        Assert.False(panel.FindControl<Button>("CleanButton")!.IsEnabled);
    });

    [Theory]
    [InlineData("{\"ProtectedFolders\":null,\"ExtraScanFolders\":null,\"ExtraGameFolders\":null,\"BackgroundProcesses\":null}")]
    [InlineData("{\"ProtectedFolders\":[null,\"/a\"],\"ExtraScanFolders\":[null,{\"Pattern\":null,\"Label\":null}],\"ExtraGameFolders\":[null]}")]
    public Task A_settings_file_full_of_nothing_does_not_lock_the_settings(string json) => _ui.Run(() =>
    {
        var monitor = Monitor();
        monitor.Settings.ProtectedFolders.Add("/mine");
        Assert.True(AppSettings.Import(monitor.Settings, json, out var merged) > 0);
        monitor.Settings.CopyFrom(merged);
        _ = new SettingsPage(monitor);
        foreach (var list in new System.Collections.IEnumerable[] { merged.ProtectedFolders, merged.ExtraScanFolders, merged.ExtraGameFolders, merged.BackgroundProcesses })
            foreach (var entry in list) Assert.NotNull(entry);
        foreach (var f in merged.ExtraScanFolders) Assert.NotNull(f.Pattern);
    });

    [Fact]
    public Task On_a_low_screen_the_flyout_keeps_its_buttons() => _ui.Run(() =>
    {
        var flyout = new FlyoutWindow(Monitor(), _ => { }) { MaxHeight = 420 };
        flyout.Begin();
        flyout.Show();
        Shots.Pump(50);
        var open = flyout.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Open Quick Sweep"));
        var bottom = open.TranslatePoint(new Point(0, open.Bounds.Height), flyout)!.Value.Y;
        Assert.InRange(bottom, 1, 420);
        Assert.InRange(flyout.Bounds.Height, 1, 420);
        flyout.Close();
    });

    [Fact]
    public Task The_flyout_shows_empty_readings_and_closes() => _ui.Run(() =>
    {
        var flyout = new FlyoutWindow(Monitor(), _ => { });
        flyout.Begin();
        flyout.Show();
        Shots.Pump(50);
        Assert.Equal("--", flyout.FindControl<TextBlock>("CpuTemp")!.Text);
        flyout.Close();
    });
}
