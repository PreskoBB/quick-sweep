using System.Text;

namespace QuickSweep.Ui;

/// <summary>"Start at login": the user's own entry in ~/.config/autostart, the way every desktop reads it.</summary>
internal static class Autostart
{
    static string ConfigHome => Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x && Path.IsPathFullyQualified(x)
        ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
    public static string FilePath => Path.Combine(ConfigHome, "autostart", "quicksweep.desktop");

    public static bool IsOn
    {
        get
        {
            try { return File.Exists(FilePath) && !File.ReadLines(FilePath).Any(l => l.Trim() == "Hidden=true"); }
            catch { return false; }
        }
    }

    /// <returns>null, or a sentence saying why it did not work</returns>
    public static string? Set(bool on)
    {
        try
        {
            if (!on) File.Delete(FilePath);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, Entry(Environment.ProcessPath ?? "quicksweep"));
            }
            return null;
        }
        catch (DirectoryNotFoundException) when (!on) { return null; }
        catch (Exception e) { return "Could not change start at login: " + e.Message; }
    }

    internal static string Entry(string program) =>
        "[Desktop Entry]\nType=Application\nName=Quick Sweep\nComment=Temperatures, memory and disk at a glance\n" +
        $"Exec={Quote(program)} --background\nIcon=quicksweep\nTerminal=false\nStartupWMClass=quicksweep\n";

    /// <summary>One quoted Exec argument, by the desktop entry rules: quoting first, then the string escape of the file.</summary>
    internal static string Quote(string argument)
    {
        var quoted = new StringBuilder("\"");
        foreach (char c in argument)
        {
            if (c is '"' or '`' or '$' or '\\') quoted.Append('\\');
            quoted.Append(c);
        }
        return quoted.Append('"').ToString().Replace("\\", "\\\\").Replace("%", "%%");
    }
}
