using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using QuickSweep.Native;

namespace QuickSweep.Core;

/// <summary>
/// An extra page that comes from a DLL of its own in the "modules" folder next to QuickSweep.exe. The DLL holds one public class with
/// this interface and an empty constructor. The page may also implement <see cref="QuickSweep.Ui.IPage"/> to hear when it is on screen.
/// tests\SampleModule is a complete one.
/// </summary>
public interface IModule
{
    /// <summary>Names the page in <c>--open=&lt;key&gt;</c>: 2 to 20 characters, lower-case letters, digits and dashes.</summary>
    string Key { get; }
    /// <summary>What the navigation shows.</summary>
    string Title { get; }
    /// <summary>Called on the UI thread when the page is first opened in a main window; closing and reopening the window makes a new page.</summary>
    UserControl CreatePage();
}

/// <summary>A loaded module with the key and title that were checked, so what a module answers later cannot change them.</summary>
public sealed record ModulePage(string Key, string Title, IModule Module);

/// <summary>
/// Finds and loads the modules. Nothing is loaded before the main window opens (or a request names a page that is not built in), so a
/// module costs nothing while Quick Sweep sits in the tray. A module runs with Quick Sweep's own rights, which are administrator rights
/// in the installed copy: there, a DLL is only loaded when nobody but an administrator could have put it where it is
/// (<see cref="ProtectedFile"/>). A module that cannot be loaded is left out and named in the log; it never stops the program.
/// </summary>
public static class Modules
{
    // the installed program checks its modules in the launcher too, which has no administrator rights: both must agree on the pages there are
    static readonly Lazy<IReadOnlyList<ModulePage>> Installed = new(() => Load(Folder,
        Elevation.IsTokenElevated || Folder.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + "\\", StringComparison.OrdinalIgnoreCase), Log.Write));

    public static string Folder => Path.Combine(AppContext.BaseDirectory, "modules");

    /// <summary>The loaded modules. None in demo mode: the pictures for the README show the program as it is published.</summary>
    public static IReadOnlyList<ModulePage> All => Demo.On ? Array.Empty<ModulePage>() : Installed.Value;

    internal static IReadOnlyList<ModulePage> Load(string folder, bool mustBeProtected, Action<string> log)
    {
        var found = new List<ModulePage>();
        string[] files;
        try { files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.dll") : Array.Empty<string>(); }
        catch (Exception e) { log("modules: could not read the folder: " + e.Message); return found; }
        foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(file);
            try
            {
                if (mustBeProtected && !ProtectedFile.IsProtected(file, out var why)) { log($"modules: {name} was not loaded: {why}"); continue; }
                var types = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(file)).GetExportedTypes()
                    .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IModule).IsAssignableFrom(t)).ToList();
                if (types.Count != 1) { log($"modules: {name} was not loaded: {types.Count} classes with IModule instead of one"); continue; }
                var m = (IModule)Activator.CreateInstance(types[0])!;
                var (key, title) = (m.Key, m.Title);
                if (Refused(key, title, found) is { } reason) { log($"modules: {name} was not loaded: {reason}"); continue; }
                found.Add(new(key, title, m));
                log($"modules: loaded {name} (page '{key}')");
            }
            catch (Exception e) { log($"modules: {name} was not loaded: {(e as TargetInvocationException)?.InnerException?.Message ?? e.Message}"); }
        }
        return found;
    }

    /// <summary>The key ends up in the allowlist of <see cref="QuickSweep.Ui.OpenRequest"/>, so it is narrow and never one that already means something.</summary>
    internal static string? Refused(string? key, string? title, List<ModulePage> found)
    {
        if (key == null || !Regex.IsMatch(key, @"\A[a-z][a-z0-9-]{1,19}\z")) return "the key is not 2 to 20 characters of a-z, 0-9 and dashes";
        if (key == Ui.OpenRequest.FlyoutKey || Ui.OpenRequest.BuiltInKeys.Contains(key) || found.Any(f => f.Key == key)) return $"the key '{key}' is taken";
        if (string.IsNullOrWhiteSpace(title)) return "it has no title";
        return null;
    }

    /// <summary>For a page that let go of something large: collects the garbage and hands the memory back to Windows.</summary>
    public static void ReleaseMemory() => Win.TrimSelf();

    /// <summary>The module's page, or one that says what went wrong: a faulty module must not leave the window half changed.</summary>
    internal static UserControl CreatePage(ModulePage m)
    {
        try { return m.Module.CreatePage() ?? throw new InvalidOperationException("it returned no page"); }
        catch (Exception e)
        {
            Log.Write($"modules: the page '{m.Key}' could not be opened: {e}");
            return new UserControl { Content = new TextBlock { Text = $"{m.Title} could not be opened. The log says why.\n\n{e.Message}", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28) } };
        }
    }
}
