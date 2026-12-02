using System.Windows;

namespace Caffeinated.App;

/// <summary>One line of text from the operator — usually a name. WPF has no InputBox.</summary>
public partial class PromptWindow : Window
{
    private PromptWindow(string title, string label, string initial, string hint)
    {
        InitializeComponent();
        Title = title;
        Label.Text = label;
        Input.Text = initial;
        Hint.Text = hint;
        Hint.Visibility = hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => { Input.Focus(); Input.SelectAll(); };
    }

    public string Answer => Input.Text.Trim();

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    /// <summary>The trimmed answer, or null if the operator cancelled.</summary>
    public static string? Ask(Window owner, string title, string label, string initial = "", string hint = "")
    {
        var dialog = new PromptWindow(title, label, initial, hint) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.Answer : null;
    }
}
