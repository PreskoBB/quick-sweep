using QuickSweep.Core;
using QuickSweep.Ui;
using Xunit;

namespace QuickSweep.Tests.Ui;

public class UiLogicTests
{
    [Fact]
    public void Switches_are_read()
    {
        var o = StartOptions.Parse(new[] { "--background", "--open=memory", "--shots=/tmp/x", "--demo", "--data=/d", "--unknown" });
        Assert.True(o.Background);
        Assert.True(o.Demo);
        Assert.Equal("memory", o.Page);
        Assert.Equal("/tmp/x", o.Shots);
        Assert.Equal("/d", o.Data);
        Assert.False(o.Version);
        Assert.True(StartOptions.Parse(new[] { "--version" }).Version);
        Assert.Null(StartOptions.Parse(new[] { "--open" }).Page);
        Assert.Null(o.Login);
        Assert.True(StartOptions.Parse(new[] { "--autostart=on" }).Login);
        Assert.False(StartOptions.Parse(new[] { "--autostart=off" }).Login);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("  memory\n", "memory")]
    [InlineData("settings", "settings")]
    [InlineData("flyout", null)]
    [InlineData("audio", null)]                    // not a page on Linux
    [InlineData("../disk", null)]
    [InlineData("disk --dump=/tmp/a", null)]
    [InlineData("MEMORY", null)]
    [InlineData("memorymemorymemorymemorymemory", null)]
    public void Only_known_page_keys_are_accepted(string sent, string? expected) => Assert.Equal(expected, OpenRequest.Parse(sent));

    [Fact]
    public void A_second_start_reaches_the_first()
    {
        var folder = Directory.CreateTempSubdirectory("qs-ui-").FullName;
        SingleInstance.FolderOverride = folder;
        try
        {
            Assert.True(SingleInstance.TryAcquire());
            var got = new System.Collections.Concurrent.BlockingCollection<string>();
            SingleInstance.Listen(got.Add);
            Assert.True(SingleInstance.Send("network"));
            Assert.True(got.TryTake(out var key, 5000));
            Assert.Equal("network", key);
            Assert.True(SingleInstance.Send(""));
            Assert.True(got.TryTake(out key, 5000));
            Assert.Equal("", key);
            // a request that is not on the list, or too long, never arrives
            Assert.True(SingleInstance.Send("rm -rf"));
            Assert.True(SingleInstance.Send(new string('a', 500)));
            Assert.False(got.TryTake(out _, 700));
        }
        finally
        {
            SingleInstance.Release();
            SingleInstance.FolderOverride = null;
            try { Directory.Delete(folder, true); } catch { }
        }
    }

    [Fact]
    public void A_hostile_client_does_not_stop_the_request_socket()
    {
        if (!OperatingSystem.IsLinux()) return;
        var folder = Directory.CreateTempSubdirectory("qs-ui-").FullName;
        SingleInstance.FolderOverride = folder;
        try
        {
            Assert.True(SingleInstance.TryAcquire());
            var got = new System.Collections.Concurrent.BlockingCollection<string>();
            SingleInstance.Listen(got.Add);
            System.Net.Sockets.Socket Connect()
            {
                var s = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
                s.Connect(new System.Net.Sockets.UnixDomainSocketEndPoint(Path.Combine(folder, "open.sock")));
                return s;
            }
            var random = new Random(1);
            for (int i = 0; i < 200; i++)
            {
                using var s = Connect();
                var junk = new byte[random.Next(0, 300)];
                random.NextBytes(junk);
                try { if (junk.Length > 0) s.Send(junk); } catch (System.Net.Sockets.SocketException) { }
            }
            foreach (var text in new[] { "../disk", "disk\0memory", "/etc/passwd", "disk;reboot", "\u0000" }) { using var s = Connect(); s.Send(System.Text.Encoding.UTF8.GetBytes(text)); }
            using var silent = Connect();                                  // says nothing and stays
            Assert.True(SingleInstance.Send("disk"));
            var seen = new List<string>();
            while (got.TryTake(out var key, 6000)) { seen.Add(key); if (key == "disk") break; }
            Assert.Equal("disk", seen[^1]);
            Assert.All(seen, k => Assert.True(k is "" or "disk", k));       // an empty request only shows the window
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(folder, "open.sock")));
        }
        finally
        {
            SingleInstance.Release();
            SingleInstance.FolderOverride = null;
            try { Directory.Delete(folder, true); } catch { }
        }
    }

    [Fact]
    public void Autostart_entry_quotes_the_program_path()
    {
        Assert.Equal("\"/opt/quicksweep\"", Autostart.Quote("/opt/quicksweep"));
        Assert.Equal("\"/home/a b/100%%/quicksweep\"", Autostart.Quote("/home/a b/100%/quicksweep"));
        // quoting puts a backslash before $, and the file format doubles it
        Assert.Equal("\"/x/\\\\$HOME\"", Autostart.Quote("/x/$HOME"));
        var entry = Autostart.Entry("/opt/quicksweep");
        Assert.Contains("\nExec=\"/opt/quicksweep\" --background\n", entry);
        Assert.StartsWith("[Desktop Entry]\n", entry);
    }

    [Fact]
    public void Notification_text_is_not_read_as_markup() => Assert.Equal("a &lt;b&gt; &amp; c", DesktopBus.Escape("a <b> & c"));

    [Theory]
    [InlineData(24)]
    [InlineData(22)]     // Plasma
    public void The_tray_icon_has_the_two_rows(int grid)
    {
        int size = grid * 2;
        var px = TrayIconRenderer.Pixels(95, 41, grid);
        Assert.Equal(size * size, px.Length);
        // every cell is 2x2 pixels, so a panel that draws the icon at half the size shows each cell as exactly one pixel
        for (int y = 0; y < size; y += 2)
            for (int x = 0; x < size; x += 2)
                Assert.True(px[y * size + x] == px[y * size + x + 1] && px[y * size + x] == px[(y + 1) * size + x + 1]);
        int Count(int fromRow, int toRow, uint colour) => px.Where((v, i) => i / size >= fromRow && i / size < toRow && v == colour).Count();
        Assert.True(Count(0, size / 2, 0xFFFF6B6B) > 50);          // CPU on top, red at 95
        Assert.True(Count(size / 2, size, 0xFFA7F3C0) > 50);       // GPU below, green at 41
        Assert.Equal(0, Count(0, size / 2, 0xFFA7F3C0));
        Assert.Contains(0xD00D0D10u, px);                           // the outline that keeps it readable on a light panel

        var missing = TrayIconRenderer.Pixels(null, null, grid);
        Assert.Contains(0xFF9CA3AFu, missing);
        // above 99 stays two digits
        Assert.Equal(TrayIconRenderer.Pixels(99, 99, grid), TrayIconRenderer.Pixels(140, 140, grid));
        // every digit draws on both grids
        for (int d = 0; d <= 9; d++) Assert.Contains(0xFFFFFFFFu, TrayIconRenderer.Pixels(d, null, grid));
    }

    [Theory]
    [InlineData("KDE", 22)]
    [InlineData("X-Cinnamon", 24)]
    [InlineData("ubuntu:GNOME", 24)]
    [InlineData(null, 24)]
    public void Plasma_gets_the_grid_of_its_tray(string? desktop, int grid) => Assert.Equal(grid, TrayIconRenderer.GridFor(desktop));

    [Fact]
    public void The_tray_item_id_can_still_be_pinned()
    {
        // TrayItemId reaches into Avalonia by name: an update that renames any of this must fail here, not silently on a desktop
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        Assert.NotNull(TrayItemId.Impl);
        var item = System.Reflection.Assembly.Load("Avalonia.FreeDesktop").GetType("Avalonia.FreeDesktop.DBusTrayIconImpl", true)!
            .GetField("_statusNotifierItemDbusObj", hidden)!.FieldType;
        Assert.NotNull(item.GetField("_id", hidden));
        Assert.NotNull(item.GetMethod("InvalidateAll"));
    }

    [Fact]
    public void Mount_points_are_shortened_for_the_narrow_column()
    {
        Assert.Equal("/", DriveRow.Short("/"));
        Assert.Equal("/home", DriveRow.Short("/home"));
        Assert.Equal("…/Backup", DriveRow.Short("/run/media/sam/Backup"));
    }

    [Fact]
    public void Swap_comes_out_of_the_commit_figures()
    {
        const long gb = 1L << 30;
        var (used, total) = FlyoutWindow.SwapOf(new MemoryStats { Total = 16 * gb, InUse = 10 * gb, Commit = 12 * gb, CommitLimit = 24 * gb });
        Assert.Equal(2 * gb, used);
        Assert.Equal(8 * gb, total);
        Assert.Equal((0, 0), FlyoutWindow.SwapOf(new MemoryStats()));
    }
}
