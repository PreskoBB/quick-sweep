using System.Windows;
using System.Windows.Controls;
using QuickSweep.Core;

namespace SampleModule;

/// <summary>The smallest module there is: one page with one line of text. Copy this folder to start your own.</summary>
public sealed class Sample : IModule
{
    public string Key => "sample";
    public string Title => "Sample";
    public UserControl CreatePage() => new() { Content = new TextBlock { Text = "Hello from a module", Margin = new Thickness(28) } };
}
