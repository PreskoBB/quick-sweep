using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace QuickSweep.Core;

/// <summary>An extra page from a DLL of its own in the "modules" folder next to the program: the same idea as on Windows, with an Avalonia page.</summary>
public interface IModule
{
    /// <summary>Names the page in <c>--open=&lt;key&gt;</c>: 2 to 20 characters, lower-case letters, digits and dashes.</summary>
    string Key { get; }
    string Title { get; }
    /// <summary>Called on the UI thread when the page is first opened in a main window. The page may implement <see cref="QuickSweep.Ui.IPage"/>.</summary>
    UserControl CreatePage();
    /// <summary>Called once at start-up on the UI thread, also when no window opens. Quick work only.</summary>
    void Start(SystemMonitor monitor) { }
    /// <summary>Called when the program ends.</summary>
    void Stop() { }
}

public sealed record ModulePage(string Key, string Title, IModule Module);

/// <summary>Loads the modules. They run with the user's own rights, like the program itself. One that fails is left out and named in the log.</summary>
public static class Modules
{
    static readonly Lazy<IReadOnlyList<ModulePage>> Installed = new(() => Load(Folder, Log.Write));

    public static string Folder => Path.Combine(AppContext.BaseDirectory, "modules");
    /// <summary>None in demo mode: the pictures for the README show the program as it is published.</summary>
    public static IReadOnlyList<ModulePage> All => Demo.On ? Array.Empty<ModulePage>() : Installed.Value;

    internal static IReadOnlyList<ModulePage> Load(string folder, Action<string> log)
    {
        var found = new List<ModulePage>();
        string[] files;
        try { files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.dll") : Array.Empty<string>(); }
        catch (Exception e) { log("modules: could not read the folder: " + e.Message); return found; }
        foreach (var file in files.OrderBy(f => f, StringComparer.Ordinal))
        {
            string name = Path.GetFileName(file);
            try
            {
                var types = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(file)).GetExportedTypes()
                    .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IModule).IsAssignableFrom(t)).ToList();
                if (types.Count != 1) { log($"modules: {name} was not loaded: {types.Count} classes with IModule instead of one"); continue; }
                var m = (IModule)Activator.CreateInstance(types[0])!;
                var (key, title) = (m.Key, m.Title);
                if (key == null || !Regex.IsMatch(key, @"\A[a-z][a-z0-9-]{1,19}\z") || Ui.PageKeys.BuiltIn.Contains(key) || found.Any(f => f.Key == key) || string.IsNullOrWhiteSpace(title))
                { log($"modules: {name} was not loaded: its key or title cannot be used"); continue; }
                found.Add(new(key, title, m));
                log($"modules: loaded {name} (page '{key}')");
            }
            catch (Exception e) { log($"modules: {name} was not loaded: {(e as TargetInvocationException)?.InnerException?.Message ?? e.Message}"); }
        }
        return found;
    }

    /// <summary>The module's page, or one that says what went wrong.</summary>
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
