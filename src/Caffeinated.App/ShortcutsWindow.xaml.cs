using System.IO;
using System.Windows;
using System.Windows.Media;

namespace Caffeinated.App;

/// <summary>Select which tool-window shortcuts to make, and where. Shown one time on the first start, and from Settings.</summary>
public partial class ShortcutsWindow : Window
{
    public sealed class Choice : ObservableObject
    {
        public required ToolShortcut Tool { get; init; }
        public string Name => Tool.Name;
        public required string Detail { get; init; }
        public ImageSource? Icon { get; init; }
        private bool _selected = true;
        public bool Selected { get => _selected; set => Set(ref _selected, value); }
    }

    private readonly List<Choice> _choices;

    /// <summary>The shortcuts that the last Create wrote (empty if it wrote none).</summary>
    public List<string> Created { get; } = new();

    /// <param name="firstStart">True for the offer at the first start (the wording says so); false from Settings.</param>
    /// <param name="dataFromEnvironment">The data folder came from CAFFEINATED_DATA: a shortcut has no environment, thus the window says so.</param>
    public ShortcutsWindow(bool firstStart, bool dataFromEnvironment)
    {
        InitializeComponent();
        if (firstStart) Heading.Text = "Welcome. Make shortcuts that open Caffeinated EMC directly in a tool window?";
        else LaterText.Text = "The program replaces a shortcut that has the same name.";
        _choices = DesktopShortcuts.All.Select(t => new Choice
        {
            Tool = t,
            Icon = Safe(() => DesktopShortcuts.Render(t, 64)),
            Detail = t.Key switch
            {
                "radiated" => "caffeinated.exe --radiated — the radiated immunity window: devices, setups, templates, Calibrate, Test Run, Review.",
                "emissions" => "caffeinated.exe --emissions — the radiated emissions window (preliminary): MXE scans with the TDK factors and limits.",
                _ => "caffeinated.exe --conducted — the conducted emissions window (preliminary): the mains port through a LISN on the MXE, with the TDK factors and limits.",
            }
        }).ToList();
        ToolList.ItemsSource = _choices;
        if (dataFromEnvironment)
            NoteText.Text = "This Caffeinated EMC found its data folder through CAFFEINATED_DATA. A shortcut starts caffeinated.exe with the environment of the Windows account. " +
                            "Set CAFFEINATED_DATA for the Windows account (not only in a console). If you do not, the shortcuts open the data folder in the folder of caffeinated.exe.";
    }

    private static ImageSource? Safe(Func<ImageSource> f) { try { return f(); } catch { return null; } }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        var tools = _choices.Where(c => c.Selected).Select(c => c.Tool).ToList();
        var folders = new List<string>();
        if (DesktopBox.IsChecked == true) folders.Add(DesktopShortcuts.DesktopFolder);
        if (StartMenuBox.IsChecked == true) folders.Add(DesktopShortcuts.StartMenuFolder);
        if (tools.Count == 0 || folders.Count == 0) { ErrorText.Text = "Select a minimum of one shortcut and one location for it."; return; }

        var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "caffeinated.exe");
        var problems = new List<string>();
        foreach (var folder in folders)
            foreach (var tool in tools)
            {
                try { Created.Add(DesktopShortcuts.Create(tool, folder, exe, DesktopShortcuts.IconFolder)); }
                catch (Exception ex) { problems.Add($"{tool.Name} in {folder}: {ex.Message}"); }
            }
        if (problems.Count > 0)
        {
            ErrorText.Text = (Created.Count > 0 ? $"The program made {Created.Count} shortcut(s). " : "") + "The program could not make: " + string.Join("; ", problems);
            return;
        }
        DialogResult = true;
    }

    /// <summary>Shows the dialog and says what was made. Returns true if shortcuts were made.</summary>
    public static bool Offer(Window owner, MainViewModel vm, bool firstStart)
    {
        var dialog = new ShortcutsWindow(firstStart, vm.Data.Origin == Caffeinated.Data.DataOrigin.Environment) { Owner = owner };
        // the welcome is also where a new PC gets the name of its station, if the station has no name yet
        var askStation = firstStart && vm.StationUnnamed;
        if (askStation) dialog.StationPanel.Visibility = Visibility.Visible;
        var made = dialog.ShowDialog() == true;
        // kept if shortcuts were made and also if they were not ("Not now" is about the shortcuts)
        if (askStation && dialog.StationBox.Text.Trim().Length > 0 && !vm.NameStation(dialog.StationBox.Text))
            Dialogs.Show(owner, "The name of the station applies now, but the program could not save it: it cannot write to the data folder.",
                "Caffeinated EMC — Station", MessageBoxButton.OK, MessageBoxImage.Warning);
        if (made)
        {
            vm.Audit.Record("shortcuts.created", "desktop shortcuts", null, null, string.Join("; ", dialog.Created));
            Dialogs.Show(owner, "The program made these shortcuts:\n\n" +string.Join("\n", dialog.Created.Select(p => "• " + p)), "Caffeinated EMC — Shortcuts",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        return made;
    }
}
