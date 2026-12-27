using QuickSweep.Core;
using QuickSweep.Native;
using Xunit;

namespace QuickSweep.Tests;

/// <summary>When a detected game begins and ends. The desktop and the clock are stand-ins; no real window or process is looked at.</summary>
public class GameWatcherTests
{
    // process ids that cannot exist, so no path is ever found for them
    static ProcInfo Proc(int pid, string name) => new(pid, 0, name, 500L << 20, 500L << 20, 500L << 20, 0, 1000 + pid, 10, 1);
    static readonly ProcInfo Guess = Proc(2_000_000_001, "SomeApp.exe"), Real = Proc(2_000_000_002, "RealGame.exe");

    sealed class Desk
    {
        public DateTime Now = new(2026, 1, 1, 20, 0, 0);
        public ProcInfo? Known, Fullscreen;
        public bool StillFullscreen = true;
        public readonly List<ProcInfo> Procs = new() { Guess, Real };
        public readonly List<string> Events = new();
        public readonly GameWatcher W;

        public Desk()
        {
            W = new GameWatcher(new AppSettings())
            {
                FindKnown = _ => Known, FindFullscreen = (_, _) => Fullscreen, HasFullscreenWindow = _ => StillFullscreen, Now = () => Now
            };
            W.Started += g => Events.Add("start " + g.ExeName);
            W.Ended += g => Events.Add("end " + g.ExeName);
        }

        public void Tick(int seconds = 5) { Now = Now.AddSeconds(seconds); W.Tick(Procs, 50); }
        public void For(int seconds) { for (int s = 0; s < seconds; s += 5) Tick(); }
    }

    static Desk WithGuess()
    {
        var d = new Desk { Fullscreen = Guess };
        d.Tick();
        d.Fullscreen = null;
        Assert.True(d.W.Current!.ByFullscreen);
        return d;
    }

    [Fact]
    public void AGuessIsKeptWhileItsWindowStaysFullscreen()
    {
        var d = WithGuess();
        d.For(3600);
        Assert.Equal(new[] { "start SomeApp.exe" }, d.Events);
    }

    [Fact]
    public void AGuessIsLetGoAfterAMinuteWithoutAFullscreenWindow()
    {
        var d = WithGuess();
        d.StillFullscreen = false;
        d.For(55);
        Assert.NotNull(d.W.Current);
        d.For(10);
        Assert.Null(d.W.Current);
        Assert.Equal(new[] { "start SomeApp.exe", "end SomeApp.exe" }, d.Events);
    }

    [Fact]
    public void AltTabDoesNotEndASession()
    {
        var d = WithGuess();
        for (int i = 0; i < 5; i++)
        {
            d.StillFullscreen = false; d.For(50);
            d.StillFullscreen = true; d.Tick();       // back in the game: the minute starts again
        }
        Assert.Equal(new[] { "start SomeApp.exe" }, d.Events);
    }

    [Fact]
    public void AGameFromAKnownFolderTakesOverFromAGuessAtOnce()
    {
        var d = WithGuess();
        d.Known = Real;
        d.Tick();
        Assert.Equal(new[] { "start SomeApp.exe", "end SomeApp.exe", "start RealGame.exe" }, d.Events);
        Assert.False(d.W.Current!.ByFullscreen);
    }

    [Fact]
    public void AGuessThatTurnsOutToBeAKnownGameGoesOnWithoutARestart()
    {
        var d = WithGuess();
        d.Known = Guess;
        d.Tick();
        d.StillFullscreen = false;
        d.For(600);
        Assert.Equal(new[] { "start SomeApp.exe" }, d.Events);
    }

    [Fact]
    public void AGameFoundByFolderStaysUntilItsProcessEnds()
    {
        var d = new Desk { Known = Real, StillFullscreen = false };
        d.Tick();
        d.Known = Guess;                              // another candidate does not replace it
        d.For(3600);
        Assert.Equal(new[] { "start RealGame.exe" }, d.Events);
        d.Known = null; d.Procs.Remove(Real);
        d.Tick();
        Assert.Equal(new[] { "start RealGame.exe", "end RealGame.exe" }, d.Events);
    }

    [Fact]
    public void AGuessEndsWithItsProcess()
    {
        var d = WithGuess();
        d.Procs.Remove(Guess);
        d.Tick();
        Assert.Equal(new[] { "start SomeApp.exe", "end SomeApp.exe" }, d.Events);
    }

    [Theory]
    [InlineData("T3 Code (Nightly).exe", true)]
    [InlineData("T3 Code.exe", true)]
    [InlineData("firefox.exe", true)]
    [InlineData("Code.exe", true)]
    [InlineData("SomeGame.exe", false)]
    public void DesktopAppsAreNeverTakenForAGame(string exe, bool ignored) => Assert.Equal(ignored, GameWatcher.IsNeverAGame(exe));
}
