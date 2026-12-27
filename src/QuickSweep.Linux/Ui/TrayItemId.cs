using System.Reflection;
using Avalonia.Controls;

namespace QuickSweep.Ui;

/// <summary>
/// A panel knows a tray item by its Id: Plasma keeps "always shown" or "hidden" and the order under it. Avalonia 12.2 puts the
/// tooltip text there, which changes with every temperature, and offers nothing to set it, so the field is written after the fact.
/// A test in UiLogicTests fails when an update of Avalonia renames what is reached for here.
/// </summary>
internal static class TrayItemId
{
    public const string Id = "quicksweep";
    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static readonly FieldInfo? Impl = typeof(TrayIcon).GetField("_impl", Hidden);

    /// <summary>Call after the tooltip changed. Does nothing while the panel has not taken the item yet.</summary>
    public static void Pin(TrayIcon tray)
    {
        try
        {
            var impl = Impl?.GetValue(tray);
            var item = impl?.GetType().GetField("_statusNotifierItemDbusObj", Hidden)?.GetValue(impl);
            if (item?.GetType().GetField("_id", Hidden) is not { } field || Id.Equals(field.GetValue(item))) return;
            field.SetValue(item, Id);
            item.GetType().GetMethod("InvalidateAll")?.Invoke(item, null);     // the panel reads the item again
        }
        catch (Exception e) { Core.Log.Write("tray item id: " + e.Message); }
    }
}
