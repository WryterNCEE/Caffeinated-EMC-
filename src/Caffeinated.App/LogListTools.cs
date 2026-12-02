using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Caffeinated.App;

/// <summary>
/// Lets an operator take a copy of the live log lists (emissions): Ctrl+C copies the selected
/// lines, and the context menu copies or saves the full log. The list does not change: it is a ListBox of
/// strings, and the view model adds strings to it. Thus the log files of the record itself do not change.
/// </summary>
public static class LogListTools
{
    /// <param name="list">A ListBox with the lines of the log as its items (the ToString of each object).</param>
    /// <param name="suggestedFolder">The folder in which Save… opens: the folder of the last record, if there is one.</param>
    /// <param name="fileStem">The stem of the suggested file name ("emissions-log").</param>
    public static void Attach(ListBox list, Func<string> suggestedFolder, string fileStem)
    {
        // Ctrl+C in the list is copy, not stop (StopKey does not act on a list that has the focus). A ListBox
        // does not handle ApplicationCommands.Copy by itself.
        list.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy,
            (_, _) => Shell.Copy(Text(list.SelectedItems.Count > 0 ? list.SelectedItems : list.Items)),
            (_, e) => e.CanExecute = list.Items.Count > 0));
        var copySelected = new MenuItem { Header = "Copy selected lines", InputGestureText = "Ctrl+C" };
        copySelected.Click += (_, _) => Shell.Copy(Text(list.SelectedItems.Count > 0 ? list.SelectedItems : list.Items));
        var copyAll = new MenuItem { Header = "Copy the whole log" };
        copyAll.Click += (_, _) => Shell.Copy(Text(list.Items));
        var save = new MenuItem { Header = "Save the log as text…" };
        save.Click += (_, _) => Save(list, suggestedFolder(), fileStem);
        var menu = new ContextMenu { Items = { copySelected, copyAll, new Separator(), save } };
        menu.Opened += (_, _) =>
        {
            var any = list.Items.Count > 0;
            copySelected.IsEnabled = any && list.SelectedItems.Count > 0;
            copyAll.IsEnabled = any;
            save.IsEnabled = any;
        };
        list.ContextMenu = menu;
    }

    /// <summary>The lines as one text, in the sequence of the list. Each line has a newline at its end.</summary>
    public static string Text(System.Collections.IEnumerable items)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var item in items) sb.Append(item?.ToString()).Append(Environment.NewLine);
        return sb.ToString();
    }

    /// <summary>A record folder, or a folder in a record folder: the folder or one of its parents contains the manifest.</summary>
    public static bool IsRecordFolder(string folder)
    {
        for (var dir = folder; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            if (File.Exists(Path.Combine(dir, "manifest.sha256"))) return true;
        return false;
    }

    private static void Save(ListBox list, string folder, string fileStem)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save the log", Filter = "Text (*.txt)|*.txt|All files|*.*", DefaultExt = ".txt",
            FileName = $"{fileStem}-{DateTime.Now:yyyyMMdd-HHmm}.txt"
        };
        // Adjacent to the record, never in it: the folder of a closed record has a manifest, and one more file
        // there makes its verification fail (rule 4). The dialog opens in the parent folder, and the code
        // refuses a folder that has a manifest.
        if (folder.Length > 0 && Directory.Exists(folder))
            dlg.InitialDirectory = IsRecordFolder(folder) ? (Path.GetDirectoryName(folder) ?? folder) : folder;
        if (dlg.ShowDialog(Window.GetWindow(list)) != true) return;
        var target = Path.GetDirectoryName(dlg.FileName) ?? "";
        if (IsRecordFolder(target))
        {
            Dialogs.Show(Window.GetWindow(list), "That folder is a closed record (it contains manifest.sha256). If you add a file there, the verification of the record will fail.\n\n" +
                                                 "Save the log in a folder adjacent to the record.", "Caffeinated EMC — Save the log", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try { File.WriteAllText(dlg.FileName, Text(list.Items)); }
        catch (Exception ex)
        {
            Dialogs.Show(Window.GetWindow(list), $"The program could not write the log to {dlg.FileName}:\n\n{ex.Message}", "Caffeinated EMC — Save the log",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
