using System.Windows;

namespace Caffeinated.App;

/// <summary>Before a calibration keys RF: where the probe must be, on the picture, and what will occur.</summary>
public partial class ProbePromptWindow : Window
{
    private bool _accepted;

    private ProbePromptWindow(object calibrateVm, string heading, string detail)
    {
        InitializeComponent();
        DataContext = calibrateVm;
        Heading.Text = heading;
        Detail.Text = detail;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) { _accepted = true; Close(); }

    /// <summary>Shows the prompt owned by <paramref name="owner"/>; true = continue. The dialog handler of the tests answers it the same as a message box (OK = continue).</summary>
    public static bool Ask(Window? owner, object calibrateVm, string heading, string detail)
    {
        if (Dialogs.Handler is { } answer)
            return answer(detail, "Caffeinated EMC — Probe position", MessageBoxButton.OKCancel) == MessageBoxResult.OK;
        var dialog = new ProbePromptWindow(calibrateVm, heading, detail);
        Dialogs.ShowOwned(dialog, owner);
        return dialog._accepted;
    }
}
