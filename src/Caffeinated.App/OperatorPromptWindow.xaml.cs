using System.Windows;

namespace Caffeinated.App;

/// <summary>The prompt between positions and bands of a radiated sweep, with the picture of what to set.</summary>
public partial class OperatorPromptWindow : Window
{
    private bool _accepted;

    private OperatorPromptWindow(string text, string position, string band)
    {
        InitializeComponent();
        var face = position.Length > 0 ? OperatorPromptControl.FaceOf(position) : "";
        Heading.Text = position.Length == 0 ? "Set up for the next points"
            : $"Set position '{position}' — {face}, antenna {(OperatorPromptControl.IsHorizontal(position) ? "horizontal" : "vertical")}";
        Picture.Position = position;
        Picture.Band = band;
        Message.Text = text;
        // Esc, Stop run or the X of the window: the window asks a question first, so that an accidental key does not stop a long run
        Closing += (_, e) =>
        {
            if (_accepted || _stopConfirmed) return;
            if (Dialogs.Show(this, "Stop the run here? RF is already off. The completed points stay in the record.", "Caffeinated EMC — Stop the run",
                             MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes) _stopConfirmed = true;
            else e.Cancel = true;
        };
    }
    private bool _stopConfirmed;

    private void Ok_Click(object sender, RoutedEventArgs e) { _accepted = true; Close(); }

    /// <summary>
    /// Shows the prompt owned by <paramref name="owner"/> and returns true to continue, false to stop. The dialog
    /// handler of the tests answers it the same as a message box (OK = continue).
    /// </summary>
    public static bool Ask(Window? owner, string text, string position, string band)
    {
        if (Dialogs.Handler is { } answer)
            return answer(text, "Caffeinated EMC — Operator action required", MessageBoxButton.OKCancel) == MessageBoxResult.OK;
        var dialog = new OperatorPromptWindow(text, position, band);
        Dialogs.ShowOwned(dialog, owner);
        return dialog._accepted;
    }
}
