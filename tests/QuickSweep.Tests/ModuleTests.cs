using System.Windows.Controls;
using QuickSweep.Core;
using QuickSweep.Ui;
using Xunit;

namespace QuickSweep.Tests;

/// <summary>Modules: one DLL each, one extra page each, and never a reason for the program not to start.</summary>
public class ModuleTests
{
    /// <summary>A modules folder with a good module between two files that are none. One folder for all tests: a DLL can be loaded from one place only.</summary>
    static readonly string Mixed = MakeMixed();

    static string MakeMixed()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "sample-module");      // the build put SampleModule.dll there
        File.WriteAllText(Path.Combine(dir, "broken.dll"), "this is not a program");
        File.WriteAllText(Path.Combine(dir, "readme.txt"), "x");
        File.Copy(typeof(FactAttribute).Assembly.Location, Path.Combine(dir, "z-library.dll"), true);
        return dir;
    }

    static (IReadOnlyList<ModulePage> found, string log) Load(string folder, bool mustBeProtected = false)
    {
        var log = new List<string>();
        return (Modules.Load(folder, mustBeProtected, log.Add), string.Join("\n", log));
    }

    static T OnSta<T>(Func<T> f)
    {
        T result = default!; Exception? error = null;
        var t = new Thread(() => { try { result = f(); } catch (Exception e) { error = e; } });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        return error == null ? result : throw error;
    }

    static string TextOf(UserControl page) => ((TextBlock)page.Content).Text;

    [Fact]
    public void WithoutAModulesFolderThereAreOnlyTheBuiltInPages()
    {
        using var sb = new Sandbox();
        var (found, log) = Load(Path.Combine(sb.Root, "modules"));
        Assert.Empty(found);
        Assert.Equal("", log);
        Assert.Equal(OpenRequest.BuiltInKeys, PageCatalog.All(null!).Select(p => p.key));
    }

    [Fact]
    public void AModuleIsLoadedAndGivesItsPage()
    {
        var (found, log) = Load(Mixed);
        var m = Assert.Single(found);
        Assert.Equal(("sample", "Sample"), (m.Key, m.Title));
        Assert.Contains("loaded SampleModule.dll", log);
        Assert.Equal("Hello from a module", OnSta(() => TextOf(Modules.CreatePage(m))));
    }

    [Fact]
    public void WhereItMustBeProtectedAModuleFromAnOrdinaryFolderIsRefused()
    {
        var (found, log) = Load(Mixed, mustBeProtected: true);
        Assert.Empty(found);
        Assert.Contains("SampleModule.dll was not loaded: not below Program Files or Windows", log);
    }

    [Fact]
    public void ADllThatIsNoModuleIsLeftOutAndNamedInTheLog()
    {
        var (found, log) = Load(Mixed);
        Assert.Single(found);
        Assert.Contains("broken.dll was not loaded", log);
        Assert.Contains("z-library.dll was not loaded", log);
        Assert.DoesNotContain("readme", log);
    }

    [Theory]
    [InlineData("sample", "Sample", true)]
    [InlineData("a1", "A", true)]
    [InlineData("two-words", "Two words", true)]
    [InlineData("a", "Too short", false)]
    [InlineData("abcdefghijklmnopqrstu", "Too long", false)]          // 21 characters
    [InlineData("Sample", "Capital", false)]
    [InlineData("1st", "Digit first", false)]
    [InlineData("-x", "Dash first", false)]
    [InlineData("a b", "Space", false)]
    [InlineData("sample\n", "Line break", false)]
    [InlineData(@"..\x", "Path", false)]
    [InlineData("", "Empty", false)]
    [InlineData(null, "None", false)]
    [InlineData("flyout", "Means something else", false)]
    [InlineData("settings", "A built-in page", false)]
    [InlineData("taken", "Another module has it", false)]
    [InlineData("sample", " ", false)]
    [InlineData("sample", null, false)]
    public void KeysAreNarrowAndNeverTakeOverAnotherPage(string? key, string? title, bool ok)
        => Assert.Equal(ok, Modules.Refused(key, title, new List<ModulePage> { Page(new Fake("taken")) }) == null);

    [Fact]
    public void EveryAllowedKeyFitsThroughTheRequestChannel()
        => Assert.All(OpenRequest.BuiltInKeys.Append(new string('a', 20)), k => Assert.True(k.Length <= 24));     // the limit in OpenRequest.Parse

    static ModulePage Page(IModule m) => new(m.Key, m.Title, m);

    sealed class Fake(string key, Func<UserControl>? page = null) : IModule
    {
        public string Key => key;
        public string Title => "Fake";
        public UserControl CreatePage() => page!();
    }

    sealed class FailingPage : UserControl, IPage
    {
        public int Calls;
        public void OnShown() { Calls++; throw new MissingMethodException("made for another version"); }
        public void OnHidden() { Calls++; throw new MissingMethodException("made for another version"); }
    }

    [Fact]
    public void APageThatFailsWhenShownOrHiddenDoesNotStopTheWindow()
        => Assert.Equal(2, OnSta(() => { var p = new FailingPage(); MainWindow.Tell(p, true); MainWindow.Tell(p, false); MainWindow.Tell(null, false); return p.Calls; }));

    [Fact]
    public void APageThatFailsBecomesAPageThatSaysSo()
    {
        Assert.Contains("no such tool", OnSta(() => TextOf(Modules.CreatePage(Page(new Fake("fake", () => throw new InvalidOperationException("no such tool")))))));
        Assert.Contains("Fake could not be opened", OnSta(() => TextOf(Modules.CreatePage(Page(new Fake("fake", () => null!))))));
    }
}
