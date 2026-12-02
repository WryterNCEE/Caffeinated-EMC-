using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Caffeinated.App;

/// <summary>
/// The message box of the app itself: it has the same theme as all other windows, the message is selectable, and
/// a glyph and also a colour show the kind. <see cref="Dialogs.Show(string, string, MessageBoxButton, MessageBoxImage)"/>
/// is a direct replacement for MessageBox.Show with the same overloads and results.
/// </summary>
public partial class DialogWindow : Window
{
    private MessageBoxResult _result = MessageBoxResult.None;
    private readonly MessageBoxButton _buttons;

    public DialogWindow(string caption, string text, MessageBoxButton buttons, MessageBoxImage icon, MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        InitializeComponent();
        _buttons = buttons;
        Title = caption;
        Heading.Text = caption;
        // what only explains (after Dialogs.More) is the tooltip of the "More ⓘ" line: the question, and every safety
        // line, stay on the dialog itself
        var more = text.IndexOf(Dialogs.More, StringComparison.Ordinal);
        Message.Text = more < 0 ? text : text[..more];
        if (more >= 0)
        {
            var detail = text[(more + Dialogs.More.Length)..].Trim();
            MoreHint.Text = detail;
            MoreRow.ToolTip = detail;
            MoreRow.Visibility = detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        var (glyph, key, fallback) = icon switch
        {
            MessageBoxImage.Error => ("✕", "CritBrush", Color.FromRgb(0xC9, 0x3B, 0x36)),
            MessageBoxImage.Warning => ("!", "WarnBrush", Color.FromRgb(0xB9, 0x78, 0x00)),
            MessageBoxImage.Question => ("?", "AccentBrush", Color.FromRgb(0x1F, 0x6F, 0xB2)),
            MessageBoxImage.Information => ("i", "AccentBrush", Color.FromRgb(0x1F, 0x6F, 0xB2)),
            _ => ("", "TextFaintBrush", Color.FromRgb(0x8C, 0x97, 0xA6))
        };
        if (glyph.Length == 0) IconRing.Visibility = Visibility.Collapsed;
        var brush = ThemeManager.BrushOf(key, fallback);
        IconGlyph.Text = glyph;
        IconGlyph.Foreground = brush;
        IconRing.BorderBrush = brush;

        // Enter answers with the default button. But an Enter that is still held from the dialog before does not answer,
        // and an Enter that arrives in the first instant does not answer. (The operator must answer on purpose a step
        // prompt whose Yes fires the generator.)
        var shown = DateTime.MaxValue;
        Loaded += (_, _) => shown = DateTime.UtcNow;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Return &&
                (e.IsRepeat || DateTime.UtcNow - shown < TimeSpan.FromMilliseconds(300))) e.Handled = true;
        };

        foreach (var (label, result, usualDefault, isCancel) in ButtonsFor(buttons))
        {
            // a caller can move the default away from the affirmative button (Enter does not switch on a laser)
            var isDefault = defaultResult == MessageBoxResult.None ? usualDefault : result == defaultResult;
            var button = new Button { Content = label, MinWidth = 84, Margin = new Thickness(8, 0, 0, 0), IsDefault = isDefault, IsCancel = isCancel };
            if (isDefault) button.Style = (Style)FindResource("PrimaryButton");
            var r = result;
            // The dialog is shown owned, not modal (Dialogs.ShowOwned): the answer closes the window; DialogResult is for ShowDialog only.
            button.Click += (_, _) => { _result = r; Close(); };
            Buttons.Children.Add(button);
        }
    }

    private static IEnumerable<(string Label, MessageBoxResult Result, bool IsDefault, bool IsCancel)> ButtonsFor(MessageBoxButton buttons) => buttons switch
    {
        MessageBoxButton.OKCancel => new[] { ("Cancel", MessageBoxResult.Cancel, false, true), ("OK", MessageBoxResult.OK, true, false) },
        MessageBoxButton.YesNo => new[] { ("No", MessageBoxResult.No, false, true), ("Yes", MessageBoxResult.Yes, true, false) },
        MessageBoxButton.YesNoCancel => new[] { ("Cancel", MessageBoxResult.Cancel, false, true), ("No", MessageBoxResult.No, false, false), ("Yes", MessageBoxResult.Yes, true, false) },
        _ => new[] { ("OK", MessageBoxResult.OK, true, true) }
    };

    /// <summary>If the operator closes the window without a button, that is the cancel answer, the same as with MessageBox.</summary>
    public MessageBoxResult Result => _result != MessageBoxResult.None ? _result : _buttons switch
    {
        MessageBoxButton.YesNo => MessageBoxResult.No,
        MessageBoxButton.OK => MessageBoxResult.OK,
        _ => MessageBoxResult.Cancel
    };
}

/// <summary>MessageBox.Show with the theme. It has the same overloads and the same results; it uses the real MessageBox if no window can own a dialog.</summary>
public static class Dialogs
{
    /// <summary>
    /// Put between a message's question and its explanation: the dialog shows what is before it and keeps what is
    /// after it behind a "More ⓘ" line (hover). Never put a safety line after it. A test's <see cref="Handler"/>,
    /// and the plain MessageBox fallback, get the whole text.
    /// </summary>
    public const string More = "\n\nⓘ ";

    public static MessageBoxResult Show(string text) => Show(null, text, "Caffeinated EMC", MessageBoxButton.OK, MessageBoxImage.None);
    public static MessageBoxResult Show(string text, string caption) => Show(null, text, caption, MessageBoxButton.OK, MessageBoxImage.None);
    public static MessageBoxResult Show(string text, string caption, MessageBoxButton buttons) => Show(null, text, caption, buttons, MessageBoxImage.None);
    public static MessageBoxResult Show(string text, string caption, MessageBoxButton buttons, MessageBoxImage icon) => Show(null, text, caption, buttons, icon);
    public static MessageBoxResult Show(Window? owner, string text, string caption) => Show(owner, text, caption, MessageBoxButton.OK, MessageBoxImage.None);
    public static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton buttons) => Show(owner, text, caption, buttons, MessageBoxImage.None);
    public static MessageBoxResult Show(string text, string caption, MessageBoxButton buttons, MessageBoxImage icon, MessageBoxResult defaultResult) => Show(null, text, caption, buttons, icon, defaultResult);

    /// <summary>
    /// Answers every dialog and does not show it (text, caption, buttons → the answer): the app-layer
    /// tests set it, because they have no window in which to show a dialog (roadmap T-3). Null in the app.
    /// </summary>
    public static Func<string, string, MessageBoxButton, MessageBoxResult>? Handler { get; set; }

    public static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton buttons, MessageBoxImage icon, MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        if (Handler is { } answer) return answer(text, caption, buttons);
        var app = Application.Current;
        if (app is null) return MessageBox.Show(text, caption, buttons, icon);
        if (!app.Dispatcher.CheckAccess())
            return app.Dispatcher.Invoke(() => Show(owner, text, caption, buttons, icon, defaultResult));

        owner ??= app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? app.MainWindow;
        if (owner is null || !owner.IsLoaded || !owner.IsVisible)
            return MessageBox.Show(text, caption, buttons, icon, defaultResult);

        var dialog = new DialogWindow(caption, text, buttons, icon, defaultResult);
        ShowOwned(dialog, owner);
        return dialog.Result;
    }

    /// <summary>
    /// Shows a dialog the same as ShowDialog does for its owner: the input of the owner is held, and the call returns
    /// when the dialog closes. But every other window stays live. ShowDialog disables every window of the
    /// process: a prompt in another tool window made the RF KILL of the radiated window dead. Here only the owner
    /// is held. The message loop continues to run (a nested frame, which ShowDialog itself uses), so the other
    /// window answers its clicks. Two such dialogs at the same time each hold their own owner; the first that is
    /// answered returns after the later dialog closes.
    /// </summary>
    public static void ShowOwned(Window dialog, Window? owner)
    {
        var app = Application.Current;
        owner ??= app?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? app?.MainWindow;
        if (owner is not { IsLoaded: true, IsVisible: true }) owner = null;
        if (owner is not null) { dialog.Owner = owner; owner.IsEnabled = false; }
        var frame = new System.Windows.Threading.DispatcherFrame();
        dialog.Closed += (_, _) =>
        {
            if (owner is not null) { owner.IsEnabled = true; if (owner.IsVisible) owner.Activate(); }
            frame.Continue = false;
        };
        dialog.Show();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }
}
