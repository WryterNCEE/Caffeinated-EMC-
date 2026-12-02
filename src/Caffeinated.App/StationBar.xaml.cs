using System.Windows;
using System.Windows.Controls;

namespace Caffeinated.App;

/// <summary>Operator · Station · the buttons to the other windows — the same control in each tool window.</summary>
public partial class StationBar : UserControl
{
    public StationBar() => InitializeComponent();

    /// <summary>The caption of the switch button ("Emissions" in the radiated window, "Radiated" in the others; the ↗ is the trailing glyph of the button).</summary>
    public string SwitchText
    {
        get => SwitchButton.Content as string ?? "";
        set => SwitchButton.Content = value;
    }

    public string SwitchToolTip
    {
        get => SwitchButton.ToolTip as string ?? "";
        set => SwitchButton.ToolTip = value;
    }

    public event RoutedEventHandler? SwitchClick;

    private void Switch_Click(object sender, RoutedEventArgs e) => SwitchClick?.Invoke(this, e);

    /// <summary>The home glyph: shows the launcher again (it is possible that the launcher was closed while this window was open — the lab's list of 2026-10-23, item 12).</summary>
    private void Home_Click(object sender, RoutedEventArgs e) => App.ShowHome();

    /// <summary>The caption of the second switch; if it is empty, the button is not shown.</summary>
    public string Switch2Text
    {
        get => SwitchButton2.Content as string ?? "";
        set
        {
            SwitchButton2.Content = value;
            SwitchButton2.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public string Switch2ToolTip
    {
        get => SwitchButton2.ToolTip as string ?? "";
        set => SwitchButton2.ToolTip = value;
    }

    public event RoutedEventHandler? Switch2Click;

    private void Switch2_Click(object sender, RoutedEventArgs e) => Switch2Click?.Invoke(this, e);

    private void NameStation_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || Window.GetWindow(this) is not { } owner) return;
        AskStationName(owner, vm);
    }

    /// <summary>Asks for the name of the station and keeps it in Settings; says so if the settings file cannot be written.</summary>
    public static void AskStationName(Window owner, MainViewModel vm)
    {
        var name = PromptWindow.Ask(owner, "Caffeinated EMC — Name this station",
            "The bench or room that this PC controls. Every record will give this name (for example 3 m chamber, Bench 2):",
            vm.Settings.StationId, "The program keeps the name in File → Settings → Station. If a radiated hardware setup has its own station, that station still has priority.");
        if (string.IsNullOrWhiteSpace(name)) return;
        if (!vm.NameStation(name))
            Dialogs.Show(owner, "The name of the station applies now, but the program could not save it: it cannot write to the data folder.",
                "Caffeinated EMC — Station", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
