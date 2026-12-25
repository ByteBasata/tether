namespace Tether.App.Media;

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Path = System.Windows.Shapes.Path;

/// <summary>
/// Shared UI builders for the workspace: buttons, icon labels and dynamic
/// theme brush helpers so every control follows runtime Light/Dark swaps.
/// </summary>
public sealed partial class MediaWorkspace
{
    private Button CreateCompactCopyButton(Func<Task> copyAction, string tooltip)
    {
        var btn = new Button
        {
            Padding = new Thickness(8, 2, 8, 2),
            Height = 24,
            Margin = new Thickness(6, 0, 0, 0),
            ToolTip = tooltip,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        btn.SetResourceReference(StyleProperty, "TetherButton");
        btn.Content = BuildIconLabel("Copy", "GeoCopy", 10);
        btn.Click += async (_, _) =>
        {
            btn.IsEnabled = false;
            try { await copyAction(); }
            catch (Exception ex) { Feedback("Media: " + ex.Message); }
            finally { btn.IsEnabled = true; }
        };
        return btn;
    }

    private Button ActionButton(string label, string icon, Func<Task> action, bool primary = false)
    {
        var button = new Button { Margin = new Thickness(0, 0, 8, 8), ToolTip = label };
        AutomationProperties.SetName(button, label);
        button.SetResourceReference(StyleProperty, primary ? "TetherPrimary" : "TetherButton");
        button.Content = BuildIconLabel(label, icon, 12);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await action(); }
            catch (Exception ex) { Feedback("Media: " + ex.Message); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    private static StackPanel BuildIconLabel(string label, string icon, double size = 12)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var path = new Path
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
        };
        path.SetResourceReference(Path.DataProperty, icon);
        path.SetResourceReference(StyleProperty, "TetherIcon");
        row.Children.Add(path);
        row.Children.Add(new TextBlock
        {
            Text = label,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        return row;
    }

    private static void SetTone(Border border, string brushKey) =>
        border.SetResourceReference(Border.BackgroundProperty, brushKey);

    private static void SetTone(TextBlock text, string brushKey) =>
        text.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
}
