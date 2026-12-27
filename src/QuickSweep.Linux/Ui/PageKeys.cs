namespace QuickSweep.Ui;

public interface IPage
{
    void OnShown();
    void OnHidden();
}

/// <summary>The built-in pages, in the order of the navigation.</summary>
public static class PageKeys
{
    public static readonly string[] BuiltIn = { "sessions", "memory", "startup", "disk", "health", "network", "settings" };
}
