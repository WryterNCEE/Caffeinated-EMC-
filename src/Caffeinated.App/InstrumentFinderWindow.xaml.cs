using System.Windows;
using Caffeinated.Drivers.Virtual;

namespace Caffeinated.App;

/// <summary>Find instruments (see <see cref="InstrumentFinderViewModel"/>): the window scans when it opens, and returns the selected roles.</summary>
public partial class InstrumentFinderWindow : Window
{
    private readonly InstrumentFinderViewModel _vm;
    private EmissionsAssignment? _result;

    private InstrumentFinderWindow(VirtualBench twin, bool simulated, IReadOnlyList<EmiPositionerChannel> known)
    {
        InitializeComponent();
        DataContext = _vm = new InstrumentFinderViewModel(twin, simulated, known)
        {
            Confirm = (text, title) => Dialogs.Show(this, text, title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes
        };
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(InstrumentFinderViewModel.IsScanning)) ScanButton.IsEnabled = !_vm.IsScanning; };
        ContentRendered += async (_, _) => await _vm.ScanAsync();
    }

    /// <summary>The selected roles, or null if the operator cancelled. <paramref name="known"/>: the channels of the station. A channel that the scan finds again keeps its name from there.</summary>
    public static EmissionsAssignment? Ask(Window owner, VirtualBench twin, bool simulated, IReadOnlyList<EmiPositionerChannel> known)
    {
        var w = new InstrumentFinderWindow(twin, simulated, known) { Owner = owner };
        return w.ShowDialog() == true ? w._result : null;
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await _vm.ScanAsync();

    private void Use_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.IsScanning) { ErrorText.Text = "The scan is in progress."; return; }
        if (_vm.Clash() is { } clash) { ErrorText.Text = clash; return; }
        var a = _vm.Assignment();
        if (!a.Any) { ErrorText.Text = "Select \"Use as\" for at least one instrument, or click Cancel."; return; }
        _result = a;
        DialogResult = true;
    }
}
