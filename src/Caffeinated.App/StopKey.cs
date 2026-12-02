using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Caffeinated.App;

/// <summary>
/// Ctrl+C stops a run (the habit from the terminal) — but not where Ctrl+C means copy: a text box, a list, a tree, a
/// grid or a combo. A window-level KeyBinding also fires from a log list (ListView claims no Copy command), and
/// the copy of a log line must never stop a run.
/// </summary>
public static class StopKey
{
    public static void Bind(Window window, Func<ICommand> stop)
    {
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.C || Keyboard.Modifiers != ModifierKeys.Control) return;
            if (CopyMeansCopy(Keyboard.FocusedElement as DependencyObject)) return;
            var command = stop();
            if (!command.CanExecute(null)) return;
            command.Execute(null);
            e.Handled = true;
        };
    }

    /// <summary>The focused element, or an element that contains it, is a control that copies on Ctrl+C.</summary>
    internal static bool CopyMeansCopy(DependencyObject? focused)
    {
        for (var d = focused; d is not null; d = Parent(d))
            if (d is TextBoxBase or ListBox or ListBoxItem or TreeView or TreeViewItem or DataGrid or DataGridCell or ComboBox or Window) return d is not Window;
        return false;
    }

    private static DependencyObject? Parent(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
}
